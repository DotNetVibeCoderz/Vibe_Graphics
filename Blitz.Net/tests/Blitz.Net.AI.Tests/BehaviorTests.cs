using System.Numerics;
using Blitz.Net.AI.Behavior;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Tests;

public class BehaviorTreeTests
{
    private static NodeStatus Run(BehaviorTree t, float dt = 0.1f) => t.CreateInstance().Tick(dt);

    [Fact]
    public void Sequence_StopsAtFirstFailure()
    {
        int third = 0;
        var tree = new BehaviorTreeBuilder().Sequence().Succeed().Fail().Do(_ => { third++; return NodeStatus.Success; }).End().Build();
        Assert.Equal(NodeStatus.Failure, Run(tree));
        Assert.Equal(0, third);
    }

    [Fact]
    public void Selector_StopsAtFirstSuccess()
    {
        int third = 0;
        var tree = new BehaviorTreeBuilder().Selector().Fail().Succeed().Do(_ => { third++; return NodeStatus.Failure; }).End().Build();
        Assert.Equal(NodeStatus.Success, Run(tree));
        Assert.Equal(0, third);
        var allFail = new BehaviorTreeBuilder().Selector().Fail().Fail().End().Build();
        Assert.Equal(NodeStatus.Failure, Run(allFail));
    }

    [Fact]
    public void Sequence_ResumesRunningChild_WithoutReTickingEarlierChildren()
    {
        int first = 0, second = 0;
        var tree = new BehaviorTreeBuilder().Sequence()
            .Do("first", _ => { first++; return NodeStatus.Success; })
            .Do("second", _ => ++second < 3 ? NodeStatus.Running : NodeStatus.Success)
            .End().Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Success, inst.Tick(0.1f));
        Assert.Equal(1, first);
        Assert.Equal(3, second);
        // a new run starts from the first child again
        inst.Tick(0.1f);
        Assert.Equal(2, first);
    }

    [Fact]
    public void Selector_ResumesRunningChild()
    {
        int a = 0;
        var tree = new BehaviorTreeBuilder().Selector()
            .Do("a", _ => { a++; return NodeStatus.Failure; })
            .Wait(0.25f)
            .End().Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Success, inst.Tick(0.1f));
        Assert.Equal(1, a);
    }

    [Fact]
    public void ReactiveSelector_HaltsLowerPriorityRunningBranch()
    {
        bool danger = false; int halted = 0;
        var tree = new BehaviorTreeBuilder().ReactiveSelector()
            .Condition("danger", _ => danger)
            .Do("patrol", _ => NodeStatus.Running, _ => halted++)
            .End().Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        danger = true;
        Assert.Equal(NodeStatus.Success, inst.Tick(0.1f));
        Assert.Equal(1, halted);
    }

    [Fact]
    public void Inverter_And_Succeeder()
    {
        Assert.Equal(NodeStatus.Failure, Run(new BehaviorTreeBuilder().Inverter().Succeed().Build()));
        Assert.Equal(NodeStatus.Success, Run(new BehaviorTreeBuilder().Inverter().Fail().Build()));
        Assert.Equal(NodeStatus.Success, Run(new BehaviorTreeBuilder().Succeeder().Fail().Build()));
    }

    [Fact]
    public void Repeater_RunsChildCountTimes_OnePerTick()
    {
        int n = 0;
        var tree = new BehaviorTreeBuilder().Repeat(3).Do(_ => { n++; return NodeStatus.Success; }).Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Success, inst.Tick(0.1f));
        Assert.Equal(3, n);
    }

    [Fact]
    public void Retry_RetriesUntilSuccess_OrGivesUp()
    {
        int tries = 0;
        var tree = new BehaviorTreeBuilder().Retry(5).Do(_ => ++tries == 3 ? NodeStatus.Success : NodeStatus.Failure).Build();
        var inst = tree.CreateInstance();
        NodeStatus s;
        do s = inst.Tick(0.1f); while (s == NodeStatus.Running);
        Assert.Equal(NodeStatus.Success, s);
        Assert.Equal(3, tries);

        var never = new BehaviorTreeBuilder().Retry(2).Fail().Build().CreateInstance();
        Assert.Equal(NodeStatus.Running, never.Tick(0.1f));
        Assert.Equal(NodeStatus.Failure, never.Tick(0.1f));
    }

    [Fact]
    public void Cooldown_BlocksUntilElapsed()
    {
        int n = 0;
        var tree = new BehaviorTreeBuilder().Cooldown(1f).Do(_ => { n++; return NodeStatus.Success; }).Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Success, inst.Tick(0.1f));
        for (int i = 0; i < 9; i++) Assert.Equal(NodeStatus.Failure, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Success, inst.Tick(0.15f));
        Assert.Equal(2, n);
    }

    [Fact]
    public void TimeLimit_FailsAndHaltsLongRunningChild()
    {
        int halted = 0;
        var tree = new BehaviorTreeBuilder().TimeLimit(0.25f).Do("forever", _ => NodeStatus.Running, _ => halted++).Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Failure, inst.Tick(0.1f));
        Assert.Equal(1, halted);
    }

    [Fact]
    public void ConditionDecorator_GatesChild()
    {
        bool ok = true; int halted = 0;
        var tree = new BehaviorTreeBuilder().If(_ => ok).Do("run", _ => NodeStatus.Running, _ => halted++).Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        ok = false;
        Assert.Equal(NodeStatus.Failure, inst.Tick(0.1f));
        Assert.Equal(1, halted);
    }

    [Fact]
    public void Wait_RunsForDuration()
    {
        var inst = new BehaviorTreeBuilder().Wait(0.5f).Build().CreateInstance();
        int ticks = 0;
        while (inst.Tick(0.1f) == NodeStatus.Running) ticks++;
        Assert.Equal(4, ticks);
    }

    [Theory]
    [InlineData(ParallelPolicy.RequireAll, ParallelPolicy.RequireOne, NodeStatus.Failure)]
    [InlineData(ParallelPolicy.RequireOne, ParallelPolicy.RequireAll, NodeStatus.Success)]
    public void Parallel_Policies(ParallelPolicy success, ParallelPolicy failure, NodeStatus expected)
    {
        var tree = new BehaviorTreeBuilder().Parallel(success, failure).Succeed().Fail().Wait(10).End().Build();
        Assert.Equal(expected, Run(tree));
    }

    [Fact]
    public void Parallel_RequireAll_WaitsForAllChildren()
    {
        var inst = new BehaviorTreeBuilder().Parallel().Wait(0.2f).Wait(0.4f).End().Build().CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        Assert.Equal(NodeStatus.Success, inst.Tick(0.1f));
    }

    [Fact]
    public void RandomSelector_IsDeterministicPerSeed_AndTriesAll()
    {
        var order = new List<int>();
        var b = new BehaviorTreeBuilder().RandomSelector();
        for (int i = 0; i < 5; i++) { int k = i; b.Do(_ => { order.Add(k); return NodeStatus.Failure; }); }
        var tree = b.End().Build();
        tree.CreateInstance(seed: 42).Tick(0.1f);
        var first = order.ToList(); order.Clear();
        tree.CreateInstance(seed: 42).Tick(0.1f);
        Assert.Equal(first, order);
        Assert.Equal([0, 1, 2, 3, 4], first.Order());
    }

    [Fact]
    public void SharedTree_KeepsPerAgentState()
    {
        var tree = new BehaviorTreeBuilder().Sequence().Wait(0.2f).Succeed().End().Build();
        var a = tree.CreateInstance(); var b = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, a.Tick(0.1f));
        Assert.Equal(NodeStatus.Success, a.Tick(0.1f));
        Assert.Equal(NodeStatus.Running, b.Tick(0.1f));
    }

    [Fact]
    public void Blackboard_TypedKeys()
    {
        var hp = BlackboardKey<int>.Create("hp");
        var target = BlackboardKey<Vector2>.Create("target");
        var bb = new Blackboard();
        bb.Set(hp, 10);
        bb.GetRef(hp) -= 3;
        bb.Set(target, new Vector2(1, 2));
        Assert.Equal(7, bb.Get(hp));
        Assert.Equal(new Vector2(1, 2), bb.Get(target));
        Assert.Equal(7, bb.Get<int>("hp"));
        Assert.False(bb.Has(BlackboardKey<int>.Create("mana")));
        var child = new Blackboard { Parent = bb };
        Assert.Equal(7, child.Get(hp));
    }

    [Fact]
    public void Tree_UsesBlackboard_AndSnapshotReportsStatuses()
    {
        var seen = BlackboardKey<bool>.Create("seen");
        var tree = new BehaviorTreeBuilder().Selector("root")
            .Sequence("attack").Condition("sees", c => c.Blackboard.Get(seen)).Do("hit", _ => NodeStatus.Success).End()
            .Do("idle", _ => NodeStatus.Running)
            .End().Build();
        var inst = tree.CreateInstance();
        Assert.Equal(NodeStatus.Running, inst.Tick(0.1f));
        var snap = new List<BtNodeDebugInfo>();
        inst.GetSnapshot(snap);
        Assert.Equal(5, snap.Count);
        Assert.Equal(NodeStatus.Failure, snap.Single(s => s.Name == "sees").Status);
        Assert.Equal(NodeStatus.Running, snap.Single(s => s.Name == "idle").Status);
        Assert.False(snap.Single(s => s.Name == "hit").TickedThisFrame);
        Assert.Contains("idle", inst.ToDebugString());
    }

    [Fact]
    public void Builder_ValidatesStructure()
    {
        Assert.Throws<InvalidOperationException>(() => new BehaviorTreeBuilder().Sequence().Succeed().Build());
        Assert.Throws<InvalidOperationException>(() => new BehaviorTreeBuilder().End());
        Assert.Throws<InvalidOperationException>(() => new BehaviorTreeBuilder().Succeed().Succeed());
        var leaf = new ConstantNode(NodeStatus.Success);
        Assert.Throws<InvalidOperationException>(() => new BehaviorTreeBuilder().Sequence().Node(leaf).Node(leaf).End().Build());
    }

    [Fact]
    public void Tick_DoesNotAllocate_AfterWarmup()
    {
        var tree = new BehaviorTreeBuilder().Selector()
            .Sequence().Condition(static _ => false).Succeed().End()
            .Parallel().Wait(1).Repeat(-1).Succeed().End()
            .End().Build();
        var inst = tree.CreateInstance();
        for (int i = 0; i < 100; i++) inst.Tick(0.016f);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) inst.Tick(0.016f);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

public class StateMachineTests
{
    private enum Mode { Idle, Chase, Attack }

    [Fact]
    public void Transitions_FireWithCallbacks_AndHistory()
    {
        bool sees = false, inRange = false;
        var log = new List<string>();
        var fsm = new StateMachine<Mode>(Mode.Idle);
        fsm.Configure(Mode.Idle).OnEnter(() => log.Add("enter idle")).OnExit(() => log.Add("exit idle")).Transition(Mode.Chase, () => sees);
        fsm.Configure(Mode.Chase).OnEnter(() => log.Add("enter chase")).Transition(Mode.Attack, () => inRange).Transition(Mode.Idle, () => !sees);
        fsm.Configure(Mode.Attack).OnUpdate(_ => log.Add("attack")).Transition(Mode.Chase, () => !inRange, minTime: 0.5f);

        fsm.Update(0.1f);
        Assert.Equal(Mode.Idle, fsm.CurrentState);
        sees = true; fsm.Update(0.1f);
        Assert.Equal(Mode.Chase, fsm.CurrentState);
        inRange = true; fsm.Update(0.1f);
        Assert.Equal(Mode.Attack, fsm.CurrentState);
        inRange = false; fsm.Update(0.1f); // min time not reached
        Assert.Equal(Mode.Attack, fsm.CurrentState);
        for (int i = 0; i < 5; i++) fsm.Update(0.1f);
        Assert.Equal(Mode.Chase, fsm.CurrentState);
        Assert.Equal([Mode.Idle, Mode.Chase, Mode.Attack], fsm.History);
        Assert.Equal(Mode.Attack, fsm.PreviousState);
        Assert.Equal(["enter idle", "exit idle", "enter chase"], log.Take(3));
        Assert.Equal("enter chase", log[^1]);
        Assert.True(log.Count(l => l == "attack") >= 4);
    }

    [Fact]
    public void AnyTransition_AndRevert()
    {
        bool hurt = false;
        var fsm = new StateMachine<Mode>(Mode.Chase);
        fsm.AnyTransition(Mode.Idle, () => hurt);
        fsm.Update(0.1f);
        Assert.Equal(Mode.Chase, fsm.CurrentState);
        hurt = true; fsm.Update(0.1f);
        Assert.Equal(Mode.Idle, fsm.CurrentState);
        hurt = false;
        Assert.True(fsm.RevertToPrevious());
        Assert.Equal(Mode.Chase, fsm.CurrentState);
        Assert.Empty(fsm.History);
    }
}

public class UtilityTests
{
    private sealed class Npc { public float Hunger, Fatigue; public string Did = ""; }

    [Fact]
    public void Curves_AreClampedAndShaped()
    {
        Assert.Equal(0.25f, ResponseCurve.Quadratic.Evaluate(0.5f), 3);
        Assert.Equal(1f, ResponseCurve.InverseLinear.Evaluate(0f), 3);
        Assert.Equal(0.5f, ResponseCurve.Logistic().Evaluate(0.5f), 3);
        Assert.Equal(1f, ResponseCurve.Threshold(0.3f).Evaluate(0.4f));
        Assert.Equal(0f, ResponseCurve.Threshold(0.3f).Evaluate(0.2f));
        Assert.InRange(ResponseCurve.Linear(5).Evaluate(1f), 0f, 1f);
    }

    [Fact]
    public void Reasoner_PicksHighestScore()
    {
        var ai = new UtilityReasoner<Npc> { Inertia = 1f };
        ai.Add("eat", n => n.Did = "eat").Consider("hunger", n => n.Hunger, ResponseCurve.Linear());
        ai.Add("sleep", n => n.Did = "sleep").Consider("fatigue", n => n.Fatigue, ResponseCurve.Linear());
        var npc = new Npc { Hunger = 0.9f, Fatigue = 0.2f };
        ai.Think(npc);
        Assert.Equal("eat", npc.Did);
        npc.Hunger = 0.1f; npc.Fatigue = 0.8f;
        ai.Think(npc);
        Assert.Equal("sleep", npc.Did);
        Assert.Equal(2, ai.LastScores.Length);
    }

    [Fact]
    public void ZeroConsideration_VetoesAction()
    {
        var a = new UtilityAction<Npc>("x").Consider("a", _ => 1f, ResponseCurve.Linear()).Consider("b", _ => 0f, ResponseCurve.Linear());
        Assert.Equal(0f, a.Score(new Npc()));
    }

    [Fact]
    public void WeightedRandomTop_IsDeterministic()
    {
        List<string> RunOnce()
        {
            var ai = new UtilityReasoner<Npc>(UtilitySelection.WeightedRandomTop, 2, seed: 9);
            ai.Add("a").Consider("c", _ => 0.6f, ResponseCurve.Linear());
            ai.Add("b").Consider("c", _ => 0.5f, ResponseCurve.Linear());
            ai.Add("c").Consider("c", _ => 0.01f, ResponseCurve.Linear());
            return Enumerable.Range(0, 50).Select(_ => ai.Select(new Npc())!.Name).ToList();
        }
        var r = RunOnce();
        Assert.Equal(r, RunOnce());
        Assert.DoesNotContain("c", r);
        Assert.Contains("a", r); Assert.Contains("b", r);
    }
}

public class SteeringTests
{
    [Fact]
    public void Seek_MovesTowardTarget_Flee_MovesAway()
    {
        var agent = new SteeringAgent(Vector2.Zero, 100, 500);
        var target = new Vector2(100, 50);
        float d0 = Vector2.Distance(agent.Position, target);
        for (int i = 0; i < 30; i++) agent.Integrate(Steering.Seek(agent.Position, agent.Velocity, target, agent.MaxSpeed), 1 / 60f);
        Assert.True(Vector2.Distance(agent.Position, target) < d0);

        var f = Steering.Flee(Vector2.Zero, Vector2.Zero, new Vector2(10, 0), 50);
        Assert.True(f.X < 0);
        Assert.Equal(Vector2.Zero, Steering.Flee(Vector2.Zero, Vector2.Zero, new Vector2(100, 0), 50, panicDistance: 20));
    }

    [Fact]
    public void Arrive_SettlesOnTarget()
    {
        var agent = new SteeringAgent(Vector2.Zero, 120, 400);
        var target = new Vector2(200, 0);
        for (int i = 0; i < 600; i++) agent.Integrate(Steering.Arrive(agent.Position, agent.Velocity, target, agent.MaxSpeed, 80), 1 / 60f);
        Assert.True(Vector2.Distance(agent.Position, target) < 2f, $"ended at {agent.Position}");
        Assert.True(agent.Velocity.Length() < 5f);
    }

    [Fact]
    public void Pursue_LeadsTarget_Evade_RunsFromPrediction()
    {
        var force = Steering.Pursue(Vector2.Zero, Vector2.Zero, new Vector2(100, 0), new Vector2(0, 50), 100);
        Assert.True(force.Y > 0); // aims ahead of a target moving down
        var ev = Steering.Evade(Vector2.Zero, Vector2.Zero, new Vector2(100, 0), new Vector2(-50, 0), 100);
        Assert.True(ev.X < 0);
    }

    [Fact]
    public void Wander_IsDeterministicAndBounded()
    {
        var rng1 = new FastRandom(5); var rng2 = new FastRandom(5);
        var s1 = new WanderState(); var s2 = new WanderState();
        for (int i = 0; i < 10; i++)
        {
            var a = Steering.Wander(new Vector2(10, 0), ref s1, ref rng1, 50);
            var b = Steering.Wander(new Vector2(10, 0), ref s2, ref rng2, 50);
            Assert.Equal(a, b);
            Assert.True(a.Length() <= 61);
        }
    }

    [Fact]
    public void ObstacleAvoidance_PushesSideways()
    {
        var obstacles = new[] { new CircleObstacle(new Vector2(50, 2), 10) };
        var f = Steering.ObstacleAvoidance(Vector2.Zero, new Vector2(10, 0), obstacles, 100, 4, 100);
        Assert.True(f.Y < 0, $"force {f}"); // obstacle slightly below the path -> steer up
        Assert.Equal(Vector2.Zero, Steering.ObstacleAvoidance(Vector2.Zero, new Vector2(10, 0), [new CircleObstacle(new Vector2(50, 40), 5)], 100, 4, 100));
    }

    [Fact]
    public void Flocking_ForcesPointTheRightWay()
    {
        Vector2[] nb = [new(1, 0), new(0, 1)];
        var sep = Steering.Separation(Vector2.Zero, nb, 5);
        Assert.True(sep.X < 0 && sep.Y < 0);
        var coh = Steering.Cohesion(Vector2.Zero, Vector2.Zero, nb, 10);
        Assert.True(coh.X > 0 && coh.Y > 0);
        var ali = Steering.Alignment(Vector2.Zero, [new(1, 0), new(1, 0)], 10);
        Assert.Equal(new Vector2(10, 0), ali);
    }

    [Fact]
    public void SpatialHash_MatchesBruteForce()
    {
        var rng = new FastRandom(3);
        var pts = new Vector2[2000];
        for (int i = 0; i < pts.Length; i++) pts[i] = new Vector2(rng.NextFloat(-500, 500), rng.NextFloat(-500, 500));
        var hash = new SpatialHash(25f, 64);
        hash.Build(pts);
        Span<int> buf = stackalloc int[2000];
        for (int q = 0; q < 50; q++)
        {
            var p = new Vector2(rng.NextFloat(-500, 500), rng.NextFloat(-500, 500));
            float r = rng.NextFloat(5, 60);
            int n = hash.Query(p, r, buf);
            var got = buf[..n].ToArray().Order().ToArray();
            var expected = Enumerable.Range(0, pts.Length).Where(i => Vector2.DistanceSquared(pts[i], p) <= r * r).ToArray();
            Assert.Equal(expected, got);
        }
    }

    [Fact]
    public void FlockSimulation_RunsDeterministically_AndKeepsSpeedLimits()
    {
        FlockSimulation Make() => new(3000, new FlockSettings { Bounds = new Rect(0, 0, 800, 600) }, seed: 11);
        var a = Make(); var b = Make();
        Blitz.Net.Jobs.JobScheduler.Enabled = true;
        for (int i = 0; i < 20; i++) a.Step(1 / 60f);
        Blitz.Net.Jobs.JobScheduler.Enabled = false;
        try { for (int i = 0; i < 20; i++) b.Step(1 / 60f); }
        finally { Blitz.Net.Jobs.JobScheduler.Enabled = !OperatingSystem.IsBrowser(); }
        Assert.True(a.Positions.SequenceEqual(b.Positions), "parallel and serial runs must match");
        foreach (var v in a.Velocities) Assert.InRange(v.Length(), a.Settings.MinSpeed - 0.01f, a.Settings.MaxSpeed + 0.01f);
        foreach (var p in a.Positions) Assert.True(p.X >= 0 && p.X < 800 && p.Y >= 0 && p.Y < 600);
    }
}

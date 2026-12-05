using System.Numerics;
using Blitz.Net.Diagnostics;
using Blitz.Net.Ecs;
using Blitz.Net.Scene;
using Xunit;

namespace Blitz.Net.Editor.Tests;

/// <summary>Moves right every update; play mode must never move the edited copy.</summary>
public sealed class Mover : Node2D
{
    public Mover() { }
    public Mover(string name) : base(name) { }
    public float Speed { get; set; } = 60;
    protected override void OnUpdate(in GameTime time)
    {
        Position += new Vector2(Speed * time.Delta, 0);
        // Busy work so per-node timing has something to measure.
        float acc = 0;
        for (int i = 0; i < 2000; i++) acc += MathF.Sqrt(i);
        if (acc < 0) Name = "never";
    }
    public override void Save(NodeWriter w) { base.Save(w); w.Write("speed", Speed); }
    public override void Load(NodeReader r) { base.Load(r); Speed = r.ReadFloat("speed", Speed); }
}

public sealed class CountSystem : SystemBase
{
    public int Runs;
    public override void Update(World world, in GameTime time) => Runs++;
}

internal sealed class EmptyGame : Game
{
    public EmptyGame(SceneTree tree) => Scene = tree;
}

/// <summary>Profiler state is global, so these run serially.</summary>
[CollectionDefinition("Profiler", DisableParallelization = true)]
public class ProfilerCollection;

[Collection("Profiler")]
public class ProfilerTests
{
    [Fact]
    public void ScopesNestAndRecordPerFrame()
    {
        Profiler.Enabled = true; Profiler.Target = null; Profiler.Clear();
        try
        {
            Assert.True(Profiler.BeginFrame());
            using (Profiler.Scope("Physics"))
            {
                using (Profiler.Scope("Broadphase")) Thread.SpinWait(1000);
                using (Profiler.Scope("Solver")) Thread.SpinWait(1000);
            }
            Profiler.EndFrame();

            var f = Profiler.GetFrame(0)!;
            var s = f.Samples;
            Assert.Equal(3, s.Length);
            Assert.Equal(("Physics", 0, -1), (s[0].Name, s[0].Depth, s[0].Parent));
            Assert.Equal(("Broadphase", 1, 0), (s[1].Name, s[1].Depth, s[1].Parent));
            Assert.Equal(("Solver", 1, 0), (s[2].Name, s[2].Depth, s[2].Parent));
            Assert.True(s[0].End >= s[2].End && s[1].End <= s[2].Start);
            Assert.True(f.Milliseconds >= s[0].Milliseconds);
        }
        finally { Profiler.Enabled = false; }
    }

    [Fact]
    public void ScopesDoNotAllocate()
    {
        Profiler.Enabled = false;
        long a = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) { using var _ = Profiler.Scope("Off"); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - a);

        Profiler.Enabled = true; Profiler.Target = null;
        try
        {
            Profiler.BeginFrame(); Profiler.EndFrame(); // warm up (allocates the ring buffer once)
            a = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < 50; frame++)
            {
                Profiler.BeginFrame();
                for (int i = 0; i < 20; i++) { using var _ = Profiler.Scope("On"); using var __ = Profiler.Scope("Inner"); }
                Profiler.EndFrame();
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - a);
        }
        finally { Profiler.Enabled = false; }
    }

    [Fact]
    public void GameTickRecordsPhasesNodesAndSystems()
    {
        NodeRegistry.Register(() => new Mover());
        var root = new Node2D("Root");
        root.AddChild(new Mover("A"));
        root.AddChild(new Mover("B")).AddChild(new Mover("C"));
        var tree = new SceneTree(root);
        var sys = tree.Systems.Add(new CountSystem());
        using var game = new EmptyGame(tree);

        Profiler.Enabled = true; Profiler.NodeTiming = true; Profiler.Target = game; Profiler.Clear();
        try
        {
            game.RunHeadless(3);
            var other = new EmptyGame(new SceneTree());
            other.RunHeadless(2); // filtered out by Target
            Assert.Equal(3, Profiler.FrameCount);

            var f = Profiler.GetFrame(0)!;
            var names = f.Samples.ToArray().Select(s => s.Name).ToList();
            foreach (var phase in new[] { "Input", "Fixed", "Update", "Draw", "Post", "Scene.Nodes", "Scene.Systems", "Scene.World" })
                Assert.Contains(phase, names);
            var nodeStat = f.NodeTypes.ToArray().Single(n => n.Name == nameof(Mover));
            Assert.Equal(3, nodeStat.Calls);
            Assert.True(nodeStat.Milliseconds > 0);
            Assert.Contains(f.Systems.ToArray(), s => s.Name == nameof(CountSystem));
            Assert.Equal(3, sys.Runs);
            // Every mover still updated exactly once per frame with timing on.
            Assert.All(root.FindChildren<Mover>(), m => Assert.Equal(3 / 60f * 60, m.Position.X, 3));
        }
        finally { Profiler.Enabled = false; Profiler.NodeTiming = false; Profiler.Target = null; }
    }

    [Fact]
    public void LogReachesSinksAboveMinimumLevel()
    {
        var got = new List<LogEntry>();
        using (Log.AddSink(e => { lock (got) got.Add(e); }))
        {
            Log.Debug("hidden");
            Log.Info("hello", "test");
            Log.Error("boom", "test");
        }
        Log.Info("after removal");
        var mine = got.Where(e => e.Category == "test").ToList();
        Assert.Equal(2, mine.Count);
        Assert.Equal(LogLevel.Error, mine[1].Level);
        Assert.DoesNotContain(got, e => e.Message == "hidden" || e.Message == "after removal");
    }
}

[Collection("Profiler")]
public class PlayModeTests
{
    [Fact]
    public void PlayRunsACloneAndStopLeavesTheEditStateUntouched()
    {
        NodeRegistry.Register(() => new Mover());
        var doc = Fixtures.Scene();
        var mover = doc.Root.AddChild(new Mover("Runner") { Position = new Vector2(5, 5) });
        string editJson = doc.Serialize();

        var game = PlayGame.FromDocument(doc, new ProjectSettings { Width = 160, Height = 90 });
        game.RunHeadless(30);
        var playMover = game.Tree!.Root.FindChild<Mover>("Runner")!;
        Assert.NotSame(mover, playMover);
        Assert.True(playMover.Position.X > 5 + 20);
        Assert.Equal(160, game.Width);

        // Pause + frame step.
        game.Paused = true;
        float x = playMover.Position.X;
        game.RunHeadless(5);
        Assert.Equal(x, playMover.Position.X);
        game.Step();
        Assert.True(playMover.Position.X > x);
        game.Dispose();

        Assert.Equal(new Vector2(5, 5), mover.Position);
        Assert.Equal(editJson, doc.Serialize());
    }

    [Fact]
    public void GameCodeExceptionsFaultTheSessionInsteadOfThrowing()
    {
        NodeRegistry.Register(() => new Thrower());
        var doc = new SceneDocument(new Node2D("Root"), Fixtures.Assets());
        doc.Root.AddChild(new Thrower());
        using var game = PlayGame.FromDocument(doc);
        Exception? seen = null;
        game.Faulted += (_, ex) => seen = ex;
        game.RunHeadless(3); // must not throw
        Assert.IsType<InvalidOperationException>(seen);
        Assert.Same(seen, game.Fault);
        Assert.True(game.Paused);
    }
}

public sealed class Thrower : Node2D
{
    protected override void OnUpdate(in GameTime time) => throw new InvalidOperationException("boom");
}

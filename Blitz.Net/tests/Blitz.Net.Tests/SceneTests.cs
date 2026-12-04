using System.Numerics;
using Blitz.Net.Assets;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Xunit;

namespace Blitz.Net.Tests;

public class SceneTests
{
    private sealed class Probe : Node2D
    {
        public static readonly List<string> Log = [];
        public Probe(string name) : base(name) { }
        protected override void OnEnterTree() { base.OnEnterTree(); Log.Add("enter:" + Name); }
        protected override void OnReady() => Log.Add("ready:" + Name);
        protected override void OnExitTree() => Log.Add("exit:" + Name);
    }

    private sealed class TestGame : Game
    {
        public TestGame() : base(new GameSettings { Width = 64, Height = 64 }) { }
    }

    [Fact]
    public void ReadyRunsChildrenFirstAndOnce()
    {
        Probe.Log.Clear();
        var tree = new SceneTree();
        var parent = new Probe("parent");
        parent.AddChild(new Probe("child"));
        tree.Root.AddChild(parent);
        var game = new TestGame { Scene = tree };
        game.RunHeadless(2);
        Assert.Equal(["enter:parent", "enter:child", "ready:child", "ready:parent"], Probe.Log);
        parent.QueueFree();
        game.RunHeadless(1);
        Assert.Equal("exit:parent", Probe.Log[^1]);
        Assert.Empty(tree.Root.Children);
    }

    [Fact]
    public void GlobalTransformComposes()
    {
        var a = new Node2D { Position = new Vector2(10, 0), Rotation = MathF.PI / 2 };
        var b = a.AddChild(new Node2D { Position = new Vector2(5, 0) });
        Assert.True(Vector2.Distance(b.GlobalPosition, new Vector2(10, 5)) < 1e-4f);
        a.Position = new Vector2(0, 0); // must invalidate the cached child transform
        Assert.True(Vector2.Distance(b.GlobalPosition, new Vector2(0, 5)) < 1e-4f);
        b.GlobalPosition = new Vector2(3, 3);
        Assert.True(Vector2.Distance(b.GlobalPosition, new Vector2(3, 3)) < 1e-4f);
    }

    [Fact]
    public void PathsAndGroups()
    {
        var tree = new SceneTree();
        var level = tree.Root.AddChild(new Node("Level"));
        var enemy = level.AddChild(new Node2D("Enemy"));
        enemy.AddToGroup("enemies");
        Assert.Same(enemy, tree.Root.GetNode<Node2D>("Level/Enemy"));
        Assert.Same(level, enemy.GetNodeOrNull(".."));
        Assert.Single(tree.GetNodesInGroup("enemies"));
        enemy.RemoveFromParent();
        Assert.Empty(tree.GetNodesInGroup("enemies"));
    }

    [Fact]
    public void PackedSceneRoundTripsWithNestedScene()
    {
        var assets = new AssetManager();
        var mem = new MemorySource();
        assets.AddSource(mem);
        using (var ms = new MemoryStream()) { TextureFactory.Solid(8, 8, Color.Red).SavePng(ms); mem.Add("red.png", ms.ToArray()); }

        var coin = new Sprite2D { Name = "Coin", TexturePath = "red.png", Position = new Vector2(1, 2) };
        coin.AddToGroup("pickups");
        mem.Add("coin.scene.json", PackedScene.Serialize(coin));

        var root = new Node2D("Level") { Position = new Vector2(5, 5), ZIndex = 3, Modulate = Color.Yellow };
        root.AddChild(new Label("Score: 0") { Name = "Hud", Position = new Vector2(4, 4) });
        root.AddChild(new SceneInstance("CoinA") { ScenePath = "coin.scene.json", Position = new Vector2(100, 0) });
        var json = PackedScene.Serialize(root);

        var copy = new PackedScene(json).Instantiate<Node2D>(assets);
        Assert.Equal(new Vector2(5, 5), copy.Position);
        Assert.Equal(3, copy.ZIndex);
        Assert.Equal(Color.Yellow, copy.Modulate);
        Assert.Equal("Score: 0", copy.GetNode<Label>("Hud").Text);
        var nested = copy.GetNode<Sprite2D>("CoinA/Coin");
        Assert.Equal(8, nested.Region!.Value.Width);
        Assert.Contains("pickups", nested.Groups);
        Assert.True(Vector2.Distance(nested.GlobalPosition, new Vector2(106, 7)) < 1e-4f);
    }

    [Fact]
    public void FixedUpdateRunsAtFixedRate()
    {
        var g = new CountingGame();
        g.Tick(0.5); // 30 fixed ticks at 60 Hz, capped by MaxFixedStepsPerFrame (5)
        Assert.Equal(5, g.Fixed);
        g.Tick(1 / 60.0 + 1e-9);
        Assert.Equal(6, g.Fixed);
    }

    private sealed class CountingGame : Game
    {
        public int Fixed;
        protected override void FixedUpdate(in GameTime time) => Fixed++;
    }

    [Fact]
    public void SceneDrawsCanvasLayerAfterWorld()
    {
        var g = new TestGame { Scene = new SceneTree() };
        var tree = g.Scene!;
        tree.Root.AddChild(new ColorRect { Size = new Vector2(64, 64), Color = Color.Red });
        var ui = tree.Root.AddChild(new CanvasLayer());
        ui.AddChild(new ColorRect { Size = new Vector2(10, 10), Color = Color.Blue });
        g.RunHeadless(1);
        Assert.Equal(Color.Blue.Packed, g.Framebuffer.GetPixel(2, 2));
        Assert.Equal(Color.Red.Packed, g.Framebuffer.GetPixel(40, 40));
    }
}

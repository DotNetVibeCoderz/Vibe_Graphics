using System.Numerics;
using Blitz.Net.Mathematics;
using Blitz.Net.Physics;
using Blitz.Net.Scene;

namespace Blitz.Net.Physics.Tests;

/// <summary>Scene-node tests (CharacterBody2D, RigidBody2D, Area2D) run against any backend.</summary>
public abstract class NodeBehaviourTests
{
    protected const float Dt = 1f / 60f;
    protected abstract IPhysicsWorld CreateWorld();

    /// <summary>A platformer-style player: gravity + horizontal input + MoveAndSlide.</summary>
    protected sealed class Player : CharacterBody2D
    {
        public float Gravity = 980f;
        public float MoveX;
        public bool JumpRequested;
        public float JumpSpeed = 400f;
        public Player() : base("Player") { Shape = PhysicsShape.Box(8, 12); }

        protected override void OnFixedUpdate(in GameTime time)
        {
            base.OnFixedUpdate(time);
            var v = Velocity;
            v.Y += Gravity * time.Delta;
            v.X = MoveX;
            if (JumpRequested && IsOnFloor()) { v.Y = -JumpSpeed; JumpRequested = false; }
            Velocity = v;
            MoveAndSlide(time.Delta);
        }
    }

    private long _tick;
    protected void Tick(SceneTree tree, int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            _tick++;
            tree.FixedUpdate(GameTime.Fixed(Dt, _tick * Dt, _tick));
        }
    }

    protected (SceneTree Tree, PhysicsWorldNode World) NewScene()
    {
        var worldNode = new PhysicsWorldNode(CreateWorld(), "Physics");
        var tree = new SceneTree(worldNode);
        return (tree, worldNode);
    }

    private static StaticBody2D Floor(Node parent, float x, float topY, float width, float height = 32)
    {
        var floor = new StaticBody2D("Floor") { Position = new Vector2(x, topY + height * 0.5f), Shape = PhysicsShape.Box(width * 0.5f, height * 0.5f) };
        parent.AddChild(floor);
        return floor;
    }

    [Fact]
    public void Character_LandsOnFloor_AndRestsWithoutJitter()
    {
        var (tree, world) = NewScene();
        Floor(world, 0, 100, 400);
        var player = world.AddChild(new Player { Position = new Vector2(0, 0) });
        Tick(tree, 90);
        Assert.True(player.IsOnFloor());
        Assert.False(player.IsOnWall());
        float y = player.Position.Y;
        Assert.InRange(y, 100 - 12 - 0.5f, 100 - 12 + 0.01f); // bottom of the 24-tall box on top of y=100
        for (int i = 0; i < 120; i++)
        {
            Tick(tree);
            Assert.True(player.IsOnFloor(), $"left the floor at tick {i}");
            Assert.Equal(y, player.Position.Y); // perfectly still
        }
        Assert.Equal(0f, player.Velocity.Y, 3);
        world.World.Dispose();
    }

    [Fact]
    public void Character_WalksAcrossTileSeams_WithoutSnagging()
    {
        var (tree, world) = NewScene();
        // 60 separate 16px tiles: seams every 16 units
        var rects = new List<Rect>();
        for (int i = 0; i < 60; i++) rects.Add(new Rect(-100 + i * 16, 100, 16, 16));
        world.AddStaticRects(rects);
        var player = world.AddChild(new Player { Position = new Vector2(0, 80) });
        Tick(tree, 30);
        Assert.True(player.IsOnFloor());
        float y = player.Position.Y;
        float x0 = player.Position.X;
        player.MoveX = 200;
        for (int i = 0; i < 120; i++)
        {
            Tick(tree);
            Assert.True(player.IsOnFloor(), $"lost the floor at tick {i}");
            Assert.False(player.IsOnWall(), $"snagged on a seam at x={player.Position.X}");
        }
        Assert.Equal(x0 + 200f * 120 * Dt, player.Position.X, 1);
        Assert.Equal(y, player.Position.Y, 3);
        world.World.Dispose();
    }

    [Fact]
    public void Character_HitsWallAndCeiling()
    {
        var (tree, world) = NewScene();
        Floor(world, 0, 100, 600);
        var wall = new StaticBody2D("Wall") { Position = new Vector2(60, 50), Shape = PhysicsShape.Box(10, 100) };
        world.AddChild(wall);
        var player = world.AddChild(new Player { Position = new Vector2(0, 80) });
        Tick(tree, 20);
        player.MoveX = 300;
        bool hitWall = false;
        for (int i = 0; i < 60; i++)
        {
            Tick(tree);
            hitWall |= player.IsOnWall();
        }
        Assert.True(hitWall);
        Assert.True(player.IsOnWall());
        Assert.True(player.IsOnFloor());
        Assert.InRange(player.Position.X, 50 - 8 - 0.5f, 50 - 8 + 0.01f);
        Assert.Equal(-1f, player.GetWallNormal().X, 3);

        // ceiling: a low roof above, then jump
        var roof = new StaticBody2D("Roof") { Position = new Vector2(0, 40), Shape = PhysicsShape.Box(30, 5) };
        world.AddChild(roof);
        player.MoveX = 0;
        player.Position = new Vector2(0, player.Position.Y);
        Tick(tree, 2);
        player.JumpRequested = true;
        bool ceiling = false;
        for (int i = 0; i < 30; i++) { Tick(tree); ceiling |= player.IsOnCeiling(); }
        Assert.True(ceiling);
        Assert.True(player.Position.Y > 45 + 12 - 0.5f, "went through the roof");
        world.World.Dispose();
    }

    [Fact]
    public void Character_DoesNotTunnel_AtHighSpeed()
    {
        var (tree, world) = NewScene();
        Floor(world, 0, 500, 200, height: 2); // 2-unit thin platform
        var player = world.AddChild(new Player { Position = new Vector2(0, 0), Gravity = 0 });
        player.Velocity = new Vector2(0, 20000); // 333 units per tick
        Tick(tree, 10);
        Assert.True(player.IsOnFloor());
        Assert.InRange(player.Position.Y, 500 - 12 - 0.5f, 500 - 12 + 0.01f);
        world.World.Dispose();
    }

    [Fact]
    public void Character_Jumps()
    {
        var (tree, world) = NewScene();
        Floor(world, 0, 100, 400);
        var player = world.AddChild(new Player { Position = new Vector2(0, 80) });
        Tick(tree, 30);
        float floorY = player.Position.Y;
        player.JumpRequested = true;
        Tick(tree, 10);
        Assert.False(player.IsOnFloor());
        Assert.True(player.Position.Y < floorY - 30);
        Tick(tree, 120);
        Assert.True(player.IsOnFloor());
        Assert.Equal(floorY, player.Position.Y, 2);
        world.World.Dispose();
    }

    [Fact]
    public void RigidBody2D_FallsAndSyncsNode()
    {
        var (tree, world) = NewScene();
        Floor(world, 0, 100, 400);
        var crate = world.AddChild(new RigidBody2D("Crate") { Position = new Vector2(0, 0), Shape = PhysicsShape.Box(10, 10) });
        Assert.True(crate.Body.IsValid);
        Tick(tree, 120);
        Assert.InRange(crate.Position.Y, 89.4f, 90.6f);
        Assert.True(crate.Mass > 0);
        crate.ApplyImpulse(new Vector2(0, -crate.Mass * 300));
        Tick(tree, 1);
        Assert.True(crate.Position.Y < 89);
        world.World.Dispose();
    }

    [Fact]
    public void Area2D_DetectsCharacterAndRigidBody()
    {
        var (tree, world) = NewScene();
        Floor(world, 0, 100, 800);
        var coin = new Area2D("Coin") { Position = new Vector2(100, 90), Shape = PhysicsShape.Circle(8) };
        var entered = new List<CollisionObject2D?>();
        var exited = new List<CollisionObject2D?>();
        coin.BodyEntered += (node, _) => entered.Add(node);
        coin.BodyExited += (node, _) => exited.Add(node);
        world.AddChild(coin);
        var player = world.AddChild(new Player { Position = new Vector2(0, 80) });
        Tick(tree, 10);
        player.MoveX = 300;
        Tick(tree, 30);
        Assert.Contains(player, entered);
        Assert.Contains(player, exited);
        Assert.False(coin.HasOverlappingBodies);

        // A crate dropped onto the area
        var crate = world.AddChild(new RigidBody2D("Crate") { Position = new Vector2(100, 0), Shape = PhysicsShape.Box(6, 6) });
        Tick(tree, 60);
        Assert.Contains(crate, entered);
        Assert.Contains(crate.Body, coin.OverlappingBodies);
        // Removing the crate node reports it leaving
        crate.RemoveFromParent();
        Assert.Contains(crate, exited);
        Assert.False(coin.HasOverlappingBodies);
        world.World.Dispose();
    }

    [Fact]
    public void Character_PushedOutOfOverlap()
    {
        var (tree, world) = NewScene();
        Floor(world, 0, 100, 400);
        // spawn the player half inside the floor
        var player = world.AddChild(new Player { Position = new Vector2(0, 95) });
        Tick(tree, 3);
        Assert.True(player.IsOnFloor());
        Assert.InRange(player.Position.Y, 100 - 12 - 0.5f, 100 - 12 + 0.01f);
        world.World.Dispose();
    }
}

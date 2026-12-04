using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Particles;
using Blitz.Net.Tilemaps;
using Xunit;

namespace Blitz.Net.Tests;

public class ContentTests
{
    private static TileSet MakeTiles(int n)
    {
        var set = new TileSet(8, 8);
        var tex = new Texture2D(8 * n, 8);
        for (int i = 0; i < n; i++) set.Add(new TextureRegion(tex, new RectI(i * 8, 0, 8, 8)));
        return set;
    }

    [Fact]
    public void TileMapHandlesNegativeCoordinatesAcrossChunks()
    {
        var map = new TileMap(MakeTiles(2), chunkSize: 4);
        map.SetTile(-1, -1, 1);
        map.SetTile(5, 3, 2);
        Assert.Equal(1, map.GetTile(-1, -1));
        Assert.Equal(2, map.GetTile(5, 3));
        Assert.Equal(0, map.GetTile(0, 0));
        Assert.Equal(new RectI(-1, -1, 7, 5), map.GetUsedCellBounds());
    }

    [Fact]
    public void MergedRectsCoverExactlyTheSolidCells()
    {
        var tiles = MakeTiles(1);
        tiles.SetFlags(1, TileFlags.Solid);
        var map = new TileMap(tiles, 8);
        map.SetFromStrings(0, 0, ["#####", "#...#", "#...#", "#####"], new Dictionary<char, ushort> { ['#'] = 1 });
        var rects = map.GetMergedRects(new RectI(0, 0, 5, 4));
        float area = rects.Sum(r => r.Width * r.Height);
        Assert.Equal(14 * 64, area);
        Assert.True(rects.Count <= 4);
        foreach (var r in rects)
            for (float y = r.Y + 4; y < r.Bottom; y += 8)
            for (float x = r.X + 4; x < r.Right; x += 8)
                Assert.True(map.IsSolid((int)(x / 8), (int)(y / 8)));
    }

    [Fact]
    public void StreamingLoadsAndUnloadsChunks()
    {
        var map = new TileMap(MakeTiles(1), 4) { Generator = new FlatGenerator() };
        for (int i = 0; i < 20; i++) map.Stream(Vector2.Zero, loadRadius: 1, unloadRadius: 2, maxNewChunks: 4);
        Assert.Equal(9, map.ChunkCount);
        for (int i = 0; i < 20; i++) map.Stream(new Vector2(1000, 0), loadRadius: 1, unloadRadius: 2, maxNewChunks: 4);
        Assert.Equal(9, map.ChunkCount); // old ones unloaded
        Assert.Equal(1, map.GetTile(1000 / 8, 0));
    }

    private sealed class FlatGenerator : IChunkGenerator
    {
        public void Generate(int cx, int cy, int size, Span<ushort> tiles) => tiles.Fill(1);
    }

    [Fact]
    public void AutoTilerEdgesPicksVariantFromNeighbours()
    {
        var map = new TileMap(MakeTiles(17), 8);
        var rule = AutoTiler.CreateSequential(AutoTileMode.Edges16, firstTileId: 2);
        bool[,] terrain = new bool[3, 3];
        terrain[1, 1] = terrain[1, 0] = terrain[2, 1] = true; // centre, north, east
        rule.Apply(map, new RectI(0, 0, 3, 3), (x, y) => x is >= 0 and < 3 && y is >= 0 and < 3 && terrain[x, y]);
        Assert.Equal(2 + (1 | 2), map.GetTile(1, 1)); // N + E
        Assert.Equal(47, AutoTiler.BlobCanonical.Length);
    }

    [Fact]
    public void SpriteAnimatorLoopsOnceAndPingPong()
    {
        var tex = new Texture2D(4, 1);
        var frames = Enumerable.Range(0, 4).Select(i => new TextureRegion(tex, new RectI(i, 0, 1, 1))).ToArray();
        var anim = new SpriteAnimator();
        anim.Add(new SpriteAnimation("once", frames, fps: 10, LoopMode.Once).WithEvent(2, "hit"));
        string? evt = null;
        anim.FrameEvent += e => evt = e;
        anim.Play("once");
        anim.Update(0.25f);
        Assert.Equal(2, anim.FrameIndex);
        Assert.Equal("hit", evt);
        anim.Update(1f);
        Assert.True(anim.IsFinished);
        Assert.Equal(3, anim.FrameIndex);

        anim.Add(new SpriteAnimation("pp", frames, 10, LoopMode.PingPong));
        anim.Play("pp");
        anim.Update(0.45f); // 0,1,2,3,2
        Assert.Equal(2, anim.FrameIndex);
    }

    [Fact]
    public void StateMachineFollowsParametersAndTriggers()
    {
        var tex = new Texture2D(1, 1);
        TextureRegion[] f = [new(tex)];
        var anim = new SpriteAnimator()
            .Add(new SpriteAnimation("idle", f)).Add(new SpriteAnimation("walk", f)).Add(new SpriteAnimation("run", f))
            .Add(new SpriteAnimation("attack", f, 10, LoopMode.Once));
        var sm = new AnimationStateMachine()
            .AddState("idle", "idle")
            .AddState(new AnimationState { Name = "move", BlendTree = new BlendTree1D("speed").Add(0.1f, "walk").Add(200, "run") })
            .AddState("attack", "attack");
        sm.AddTransition("idle", "move").When("speed", CompareOp.Greater, 0.1f);
        sm.AddTransition("move", "idle").When("speed", CompareOp.Less, 0.1f);
        sm.AddTransition(null, "attack").When("attack", CompareOp.Trigger);
        sm.AddTransition("attack", "idle", exitTime: 1f);

        sm.Update(0.016f, anim);
        Assert.Equal("idle", anim.Current!.Name);
        sm.SetFloat("speed", 50); sm.Update(0.016f, anim);
        Assert.Equal("walk", anim.Current.Name);
        sm.SetFloat("speed", 300); sm.Update(0.016f, anim);
        Assert.Equal("run", anim.Current.Name);
        sm.SetTrigger("attack"); sm.Update(0.016f, anim);
        Assert.Equal("attack", sm.CurrentState);
        anim.Update(0.2f); sm.Update(0.016f, anim);
        Assert.Equal("idle", sm.CurrentState);
    }

    [Fact]
    public void TweenSequencesAndYoyo()
    {
        float x = 0; bool done = false;
        var tweens = new TweenManager();
        tweens.Create().To(v => x = v, 0, 10, 1f, Ease.Linear).Delay(0.5f).Call(() => done = true);
        tweens.Update(0.5f); Assert.Equal(5, x, 3);
        tweens.Update(0.75f); Assert.Equal(10, x, 3); Assert.False(done);
        tweens.Update(0.3f); Assert.True(done);
        Assert.Equal(0, tweens.Count);

        float y = 0;
        tweens.Create().To(v => y = v, 0, 1, 1f, Ease.Linear).SetLoops(2, yoyo: true);
        tweens.Update(1.5f);
        Assert.Equal(0.5f, y, 3);
        tweens.Update(1f);
        Assert.Equal(0f, y, 3);
    }

    [Fact]
    public void EasingEndpoints()
    {
        foreach (Ease e in Enum.GetValues<Ease>())
        {
            Assert.Equal(0f, Easing.Evaluate(e, 0f), 3);
            Assert.Equal(1f, Easing.Evaluate(e, 1f), 3);
        }
    }

    [Fact]
    public void ParticleKernelIntegratesAndCompacts()
    {
        var b = new ParticleBuffers(64) { Count = 40 };
        for (int i = 0; i < 40; i++) { b.Life[i] = b.MaxLife[i] = i < 20 ? 0.05f : 1f; b.VelocityX[i] = 10; }
        var forces = new ParticleForces { GravityY = 100 };
        ManagedParticleKernel.Instance.Update(b, forces, 0.1f);
        b.Compact();
        Assert.Equal(20, b.Count);
        Assert.Equal(1f, b.PositionX[0], 3);
        Assert.Equal(1f, b.PositionY[0], 3); // v = 10 after one step, * 0.1
    }

    [Fact]
    public void InputEdgesAndShortTaps()
    {
        var input = new InputState();
        input.SetKey(Keys.Space, true);
        input.SetKey(Keys.Space, false); // released before the frame: still counts as a press
        input.BeginFrame();
        Assert.True(input.IsActionPressed("jump"));
        input.BeginFrame();
        Assert.False(input.IsDown(Keys.Space));
        input.SetKey(Keys.D, true); input.BeginFrame();
        Assert.Equal(new Vector2(1, 0), input.MoveVector());
    }

    [Fact]
    public void FastRandomIsDeterministicAndUniform()
    {
        var a = new FastRandom(7); var b = new FastRandom(7);
        int[] buckets = new int[10];
        for (int i = 0; i < 100_000; i++)
        {
            Assert.Equal(a.NextUInt(), b.NextUInt());
            buckets[new FastRandom((ulong)i).Next(10)]++;
        }
        Assert.All(buckets, c => Assert.InRange(c, 9_000, 11_000));
    }
}

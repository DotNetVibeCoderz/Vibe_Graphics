using System.Numerics;
using System.Text.Json;
using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;
using Xunit;

namespace Blitz.Net.Tests;

/// <summary>JSON round trips of the content nodes that now save with the scene.</summary>
public class ContentSerializationTests
{
    private static T RoundTrip<T>(T node, out string json, out string json2) where T : Node
    {
        json = PackedScene.Serialize(node);
        var copy = new PackedScene(json).Instantiate<T>();
        json2 = PackedScene.Serialize(copy);
        return copy;
    }

    [Fact]
    public void TileMapNodeRoundTripsChunksDefsAndTerrains()
    {
        var node = new TileMapNode("Ground") { Position = new Vector2(8, 16), Parallax = new Vector2(0.5f, 1) };
        node.SetTileSet(new Texture2D(64, 32), null, 16, 16); // 8 tiles
        node.Map.SetTile(-3, -40, 5);
        node.Map.FillRect(0, 0, 10, 3, 2);
        node.Map.SetTile(70, 5, 7);
        node.Map.TileSet.SetFlags(2, TileFlags.Solid | TileFlags.Opaque);
        node.Map.TileSet[4].Properties = new() { ["material"] = "wood" };
        node.Map.TileSet[5].NavCost = 3;
        node.Terrains.Add(new TileTerrain("Grass", AutoTileMode.Blob47, 1));

        var copy = RoundTrip(node, out var json, out var json2);

        Assert.Equal(json, json2);
        Assert.Equal(5, copy.Map.GetTile(-3, -40));
        Assert.Equal(2, copy.Map.GetTile(9, 2));
        Assert.Equal(0, copy.Map.GetTile(10, 2));
        Assert.Equal(7, copy.Map.GetTile(70, 5));
        Assert.Equal(TileFlags.Solid | TileFlags.Opaque, copy.Map.TileSet.GetFlags(2));
        Assert.Equal(0, copy.Map.TileSet[2].NavCost);
        Assert.Equal("wood", copy.Map.TileSet[4].Properties!["material"]);
        Assert.Equal(3, copy.Map.TileSet[5].NavCost);
        Assert.Equal(new TileTerrain("Grass", AutoTileMode.Blob47, 1), copy.Terrains[0]);
        Assert.Equal(new Vector2(0.5f, 1), copy.Parallax);
    }

    [Fact]
    public void TileChunksAreEncodedCompactly()
    {
        var node = new TileMapNode();
        node.Map.FillRect(0, 0, 32, 32, 1); // one full chunk of the same tile
        string json = PackedScene.Serialize(node, indented: false);
        using var doc = JsonDocument.Parse(json);
        var chunks = doc.RootElement.GetProperty("props").GetProperty("chunks");
        Assert.Equal(1, chunks.GetArrayLength());
        Assert.Equal(4, chunks[0].GetProperty("rle").GetBytesFromBase64().Length); // one (count, id) run
        Assert.True(json.Length < 300, json);
    }

    [Fact]
    public void TileMapNodeReadsTheLegacyCellFormat()
    {
        const string json = """{"type":"TileMapNode","name":"Old","props":{"tileSize":[16,16],"cells":[2,3,3,2],"tiles":[1,0,4,0,2,0]}}""";
        var node = new PackedScene(json).Instantiate<TileMapNode>();
        Assert.Equal(1, node.Map.GetTile(2, 3));
        Assert.Equal(4, node.Map.GetTile(4, 3));
        Assert.Equal(2, node.Map.GetTile(3, 4));
        Assert.Equal(0, node.Map.GetTile(3, 3));
    }

    [Fact]
    public void LightNodesRoundTripAndSwitchKind()
    {
        var point = new LightNode2D { Position = new Vector2(10, 20) };
        var p = (PointLight2D)point.Light;
        p.Color = new Color(255, 180, 70); p.Radius = 90; p.Flicker = 0.25f; p.CastShadows = false;
        var copy = RoundTrip(point, out var json, out var json2);
        Assert.Equal(json, json2);
        var cp = Assert.IsType<PointLight2D>(copy.Light);
        Assert.Equal(90f, cp.Radius);
        Assert.Equal(0.25f, cp.Flicker);
        Assert.False(cp.CastShadows);

        var spot = new LightNode2D(new SpotLight2D { Direction = 1.2f, ConeAngle = 0.8f, Radius = 300 }, "Spot");
        var sc = RoundTrip(spot, out json, out json2);
        Assert.Equal(json, json2);
        var s = Assert.IsType<SpotLight2D>(sc.Light);
        Assert.Equal(1.2f, s.Direction);
        Assert.Equal(0.8f, s.ConeAngle);
    }

    [Fact]
    public void LightingEnvironmentCreatesTheLightingSystem()
    {
        var root = new Node2D("Level");
        root.AddChild(new LightingEnvironment2D("Env") { Ambient = new Color(10, 20, 30), AmbientIntensity = 0.5f });
        root.AddChild(new LightNode2D { Name = "Torch" });
        var tree = new SceneTree(new PackedScene(PackedScene.Serialize(root)).Instantiate());
        Assert.NotNull(tree.Lighting);
        Assert.Equal(new Color(10, 20, 30), tree.Lighting!.Ambient);
        Assert.Equal(0.5f, tree.Lighting.AmbientIntensity);
        Assert.Single(tree.Lighting.Lights);
    }

    [Fact]
    public void AnimationPlayerClipsRoundTripAndRebind()
    {
        var root = new Node2D("Root");
        var hero = root.AddChild(new Sprite2D("Hero"));
        var player = root.AddChild(new AnimationPlayer { Autoplay = "bob" });
        var clip = player.Add(new AnimationClip("bob") { Loop = LoopMode.PingPong, LengthOverride = 2 });
        clip.Tracks.Add(new PropertyTrack("Hero", "position", TrackValueKind.Vector2).Key(0, Vector2.Zero, Ease.OutQuad).Key(1, new Vector2(10, -4)));
        clip.Tracks.Add(new PropertyTrack("Hero", "modulate", TrackValueKind.Color).Key(0, new Vector4(1, 1, 1, 1)).Key(1, new Vector4(1, 0, 0, 0.5f)));
        clip.Tracks.Add(new PropertyTrack("Hero", "rotation", TrackValueKind.Angle).Key(0, 3f).Key(1, -3f));

        string json = PackedScene.Serialize(root);
        var copyRoot = new PackedScene(json).Instantiate();
        Assert.Equal(json, PackedScene.Serialize(copyRoot));
        var copyPlayer = copyRoot.FindChild<AnimationPlayer>()!;
        var copyClip = copyPlayer.GetClip("bob")!;
        Assert.Equal(LoopMode.PingPong, copyClip.Loop);
        Assert.Equal(2f, copyClip.Length);
        Assert.Equal(Ease.OutQuad, ((PropertyTrack)copyClip.Tracks[0]).Keys[0].Ease);

        var tree = new SceneTree(copyRoot);
        tree.Update(new GameTime(0.016f, 0.016, 1)); // first update makes nodes ready: autoplay starts
        Assert.True(copyPlayer.Playing);
        copyPlayer.Seek(1);
        var copyHero = (Sprite2D)copyRoot.Children[0];
        Assert.Equal(new Vector2(10, -4), copyHero.Position);
        Assert.InRange(copyHero.Modulate.A, 126, 129);
        // Shortest-arc angle interpolation: halfway between 3 and -3 rad goes through pi, not 0.
        copyPlayer.Seek(0.5f);
        Assert.True(MathF.Abs(MathF.Abs(copyHero.Rotation) - MathF.PI) < 0.01f, copyHero.Rotation.ToString());
    }

    [Fact]
    public void AnimatedSpriteAndStateMachineRoundTrip()
    {
        var sprite = new AnimatedSprite2D("Slime") { TexturePath = "sprites/slime.png", Autoplay = "idle" };
        var sheet = new Texture2D(64, 32);
        var idle = new SpriteAnimation("idle", [new(sheet, new RectI(0, 0, 16, 16)), new(sheet, new RectI(16, 0, 16, 16))], 6);
        var hop = new SpriteAnimation("hop", [new(sheet, new RectI(0, 16, 16, 16)), new(sheet, new RectI(16, 16, 16, 16))], 10, LoopMode.Once)
            .WithEvent(1, "land").WithFrameDuration(0, 0.25f);
        sprite.Animator.Add(idle).Add(hop);
        var sm = new AnimationStateMachine();
        sm.AddState("Idle", "idle");
        sm.AddState(new AnimationState { Name = "Move", BlendTree = new BlendTree1D("speed").Add(0, "idle").Add(1, "hop"), SpeedParameter = "speed", SpeedMultiplier = 2 });
        sm.AddTransition("Idle", "Move").When("speed", CompareOp.Greater, 0.1f);
        sm.AddTransition(null, "Idle", exitTime: 1).When("reset", CompareOp.Trigger);
        sm.SetFloat("speed", 0.5f);
        sprite.StateMachine = sm;

        var copy = RoundTrip(sprite, out var json, out var json2);
        Assert.Equal(json, json2);
        Assert.Equal(new RectI(16, 16, 16, 16), copy.Animator.Library["hop"].Frames[1].Source);
        Assert.Equal(0.25f, copy.Animator.Library["hop"].Durations[0]);
        Assert.Equal("land", copy.Animator.Library["hop"].Events[1]);
        Assert.Equal(LoopMode.Once, copy.Animator.Library["hop"].Loop);
        var csm = copy.StateMachine!;
        Assert.Equal("Idle", csm.EntryState);
        Assert.Equal("speed", csm.GetState("Move")!.BlendTree!.Parameter);
        Assert.Null(csm.Transitions[1].From);
        Assert.Equal(1f, csm.Transitions[1].ExitTime);
        Assert.Equal(CompareOp.Trigger, csm.Transitions[1].Conditions[0].Op);
        csm.Update(0.016f, copy.Animator);
        Assert.Equal("Move", csm.CurrentState);
    }

    [Fact]
    public void SkeletonRoundTripsBonesRestAndPose()
    {
        var sk = new Skeleton2D("Robot") { TexturePath = "sprites/robot.png", DrawBones = true };
        var hip = sk.AddBone("Hip", null, Vector2.Zero, -MathF.PI / 2, 18);
        hip.Attachment = new TextureRegion(new Texture2D(32, 16), new RectI(0, 0, 18, 14));
        hip.AttachmentPivot = new Vector2(0, 7);
        var arm = sk.AddBone("Arm", "Hip", new Vector2(15, 7), MathF.PI, 10);
        arm.Rotation = 2.5f; // posed away from rest
        arm.DrawOrder = 2;
        sk.RefreshDrawOrder();

        var copy = RoundTrip(sk, out var json, out var json2);
        Assert.Equal(json, json2);
        Assert.Equal(2, copy.Bones.Count);
        Assert.Same(copy.Bones[0], copy.Bones[1].Parent);
        Assert.Equal(2.5f, copy.Bones[1].Rotation);
        Assert.Equal(MathF.PI, copy.Bones[1].RestRotation);
        Assert.Equal(new RectI(0, 0, 18, 14), copy.Bones[0].Attachment!.Value.Source);
        Assert.True(copy.DrawBones);

        var binding = PropertyBindings.Resolve(copy, "bone:Arm:rotation")!;
        binding.Set(new Vector4(1, 0, 0, 0));
        Assert.Equal(1f, copy.Bones[1].Rotation);
        Assert.Equal(TrackValueKind.Angle, binding.Kind);
    }
}

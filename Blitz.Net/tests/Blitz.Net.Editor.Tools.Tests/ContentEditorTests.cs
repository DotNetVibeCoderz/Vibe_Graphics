using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Assets;
using Blitz.Net.Editor.Nodes;
using Blitz.Net.Editor.Tools.Animation;
using Blitz.Net.Editor.Tools.Bones;
using Blitz.Net.Editor.Tools.StateMachine;
using Blitz.Net.Editor.Tools.Tilemap;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;
using Xunit;

namespace Blitz.Net.Editor.Tools.Tests;

internal static class Fixtures
{
    /// <summary>A scene with a 64-tile map (8×8 grid of 16 px tiles), a sprite, a skeleton and an animation player.</summary>
    public static (SceneDocument Doc, TileMapNode Map) Scene()
    {
        EditorNodes.Register();
        var root = new Node2D("Level");
        var map = root.AddChild(new TileMapNode("Ground"));
        map.SetTileSet(new Texture2D(128, 128), null, 16, 16);
        root.AddChild(new Sprite2D("Hero") { Position = new Vector2(10, 20) });
        root.AddChild(new AnimationPlayer());
        return (new SceneDocument(root, new AssetManager()), map);
    }

    public static string Serialize(SceneDocument doc) => PackedScene.Serialize(doc.Root, indented: false);
}

public class TileStrokeTests
{
    [Fact]
    public void StrokeIsOneUndoStepHoldingOnlyChangedCells()
    {
        var (doc, map) = Fixtures.Scene();
        map.Map.SetTile(1, 0, 3);
        string before = Fixtures.Serialize(doc);

        var s = new TileStroke(map.Map);
        foreach (var (x, y) in TileBrushes.Line(0, 0, 4, 0)) TileBrushes.Stamp(s, TileStamp.Single(3), x, y); // (1,0) already 3
        s.Set(2, 0, 5);
        s.Set(2, 0, 3); // painted over, then back to what the stroke itself painted
        s.Set(9, 9, 7);
        s.Set(9, 9, 0); // painted and erased again: no net change
        var changes = s.Changes();
        Assert.Equal([new TileCellChange(0, 0, 0, 3), new TileCellChange(2, 0, 0, 3), new TileCellChange(3, 0, 0, 3), new TileCellChange(4, 0, 0, 3)], changes);

        doc.Undo.Push(new TileStrokeCommand(doc, map, changes));
        string after = Fixtures.Serialize(doc);
        Assert.Equal(1, doc.Undo.History.Count);
        doc.Undo.Undo();
        Assert.Equal(before, Fixtures.Serialize(doc));
        doc.Undo.Redo();
        Assert.Equal(after, Fixtures.Serialize(doc));
    }

    [Fact]
    public void RectanglePreviewRevertsBeforeRepainting()
    {
        var (_, map) = Fixtures.Scene();
        var s = new TileStroke(map.Map);
        TileBrushes.Area(s, TileBrushes.Rect(0, 0, 3, 3), TileStamp.Single(2), 0, 0, false);
        s.Revert();
        TileBrushes.Area(s, TileBrushes.Rect(0, 0, 1, 0), TileStamp.Single(2), 0, 0, false);
        Assert.Equal(2, s.Changes().Length);
        Assert.Equal(0, map.Map.GetTile(3, 3));
    }

    [Fact]
    public void StampPatternRepeatsFromTheAnchor()
    {
        var (_, map) = Fixtures.Scene();
        var stamp = TileStamp.FromPalette(8, 0, 0, 2, 1); // ids 1, 2
        var s = new TileStroke(map.Map);
        TileBrushes.Area(s, TileBrushes.Rect(5, 0, 8, 0), stamp, 5, 0, false);
        Assert.Equal([1, 2, 1, 2], Enumerable.Range(5, 4).Select(x => (int)map.Map.GetTile(x, 0)));
    }

    [Fact]
    public void FloodFillStaysInsideTheRegionAndBounds()
    {
        var (_, map) = Fixtures.Scene();
        // A 5×5 box outline of tile 1 with an empty inside.
        foreach (var (x, y) in TileBrushes.Rect(0, 0, 4, 4)) if (x is 0 or 4 || y is 0 or 4) map.Map.SetTile(x, y, 1);
        var inside = TileBrushes.FloodRegion(map.Map, 2, 2);
        Assert.Equal(9, inside.Count);
        var outside = TileBrushes.FloodRegion(map.Map, -1, -1);
        Assert.True(outside.Count < 100, $"unbounded fill: {outside.Count}"); // bounded by the used area + 1
        Assert.DoesNotContain((2, 2), outside);
    }

    [Fact]
    public void Edges16TerrainBrushPicksVariantsAndRefreshesNeighbours()
    {
        var (_, map) = Fixtures.Scene();
        var terrain = new TileTerrain("Grass", AutoTileMode.Edges16, 17); // ids 17..32 = mask 0..15
        var s = new TileStroke(map.Map);
        TileBrushes.PaintTerrain(s, terrain, [(0, 0), (1, 0), (2, 0)], erase: false);
        // N=1 E=2 S=4 W=8: left end has E, middle has E+W, right end has W.
        Assert.Equal(17 + 2, map.Map.GetTile(0, 0));
        Assert.Equal(17 + 10, map.Map.GetTile(1, 0));
        Assert.Equal(17 + 8, map.Map.GetTile(2, 0));

        TileBrushes.PaintTerrain(s, terrain, [(1, 1)], erase: false); // below the middle
        Assert.Equal(17 + 1, map.Map.GetTile(1, 1));
        Assert.Equal(17 + 14, map.Map.GetTile(1, 0)); // the neighbour gained S

        TileBrushes.PaintTerrain(s, terrain, [(1, 0)], erase: true);
        Assert.Equal(0, map.Map.GetTile(1, 0));
        Assert.Equal(17, map.Map.GetTile(0, 0)); // isolated now
        Assert.Equal(17, map.Map.GetTile(1, 1));
    }

    [Fact]
    public void WangTerrainPaintsTheFourTilesAroundAVertex()
    {
        var (_, map) = Fixtures.Scene();
        var terrain = new TileTerrain("Sand", AutoTileMode.WangCorners16, 17);
        var s = new TileStroke(map.Map);
        TileBrushes.PaintTerrain(s, terrain, [(5, 5)], erase: false);
        // Vertex (5,5) is NW of tile (5,5)=8, NE of (4,5)=1, SE of (4,4)=2, SW of (5,4)=4.
        Assert.Equal(17 + 8, map.Map.GetTile(5, 5));
        Assert.Equal(17 + 1, map.Map.GetTile(4, 5));
        Assert.Equal(17 + 2, map.Map.GetTile(4, 4));
        Assert.Equal(17 + 4, map.Map.GetTile(5, 4));
        TileBrushes.PaintTerrain(s, terrain, [(6, 5)], erase: false);
        Assert.Equal(17 + 8 + 1, map.Map.GetTile(5, 5)); // both top corners of tile (5,5)
        TileBrushes.PaintTerrain(s, terrain, [(5, 5), (6, 5)], erase: true);
        Assert.Empty(s.Changes());
    }

    [Fact]
    public void TilePropertyEditsAreUndoable()
    {
        var (doc, map) = Fixtures.Scene();
        string before = TileEditCommands.Get(map, "tileDefs", "{}");
        map.Map.TileSet.SetFlags(4, TileFlags.Solid | TileFlags.Hazard);
        map.Map.TileSet[4].Properties = new() { ["damage"] = "3" };
        string after = TileEditCommands.Get(map, "tileDefs", "{}");
        doc.Undo.Execute(new SetPropertyCommand(doc, map, "tileDefs", before, after));
        doc.Undo.Undo();
        Assert.Equal(TileFlags.None, map.Map.TileSet.GetFlags(4));
        Assert.Null(map.Map.TileSet[4].Properties);
        doc.Undo.Redo();
        Assert.Equal(TileFlags.Solid | TileFlags.Hazard, map.Map.TileSet.GetFlags(4));
        Assert.Equal("3", map.Map.TileSet[4].Properties!["damage"]);
    }
}

public class TimelineTests
{
    private static (SceneDocument Doc, AnimationPlayer Player, Sprite2D Hero) Setup()
    {
        var (doc, _) = Fixtures.Scene();
        return (doc, doc.Root.FindChild<AnimationPlayer>()!, doc.Root.FindChild<Sprite2D>()!);
    }

    [Fact]
    public void KeyingCreatesClipTrackAndKeyFromTheCurrentValue()
    {
        var (doc, player, hero) = Setup();
        TimelineOps.Edit(doc, player, p => TimelineOps.KeyCurrentValue(p, "walk", hero, "position", 0));
        hero.Position = new Vector2(50, 20);
        TimelineOps.Edit(doc, player, p => TimelineOps.KeyCurrentValue(p, "walk", hero, "position", 0.5f));
        var track = (PropertyTrack)player.GetClip("walk")!.Tracks.Single();
        Assert.Equal("Hero", track.NodePath);
        Assert.Equal(TrackValueKind.Vector2, track.Kind);
        Assert.Equal([0f, 0.5f], track.Keys.Select(k => k.Time));
        Assert.Equal(new Vector4(50, 20, 0, 0), track.Keys[1].Value);

        player.SetCurrent("walk");
        player.Seek(0.25f);
        Assert.Equal(new Vector2(30, 20), hero.Position);
    }

    [Fact]
    public void MoveSnapDeleteAndEaseAreUndoable()
    {
        var (doc, player, hero) = Setup();
        TimelineOps.Edit(doc, player, p =>
        {
            var clip = p.Add(new AnimationClip("c"));
            clip.Tracks.Add(new PropertyTrack("Hero", "rotation", TrackValueKind.Angle).Key(0, 0f).Key(0.5f, 1f).Key(1, 2f));
        });
        string start = TimelineOps.ClipsJson(player);
        var clip = player.GetClip("c")!;

        TimelineOps.Edit(doc, player, _ => TimelineOps.MoveKeys(clip, [(0, 1)], 0.31f, 30)); // 0.81 → snaps to 0.8 (24/30)
        var keys = ((PropertyTrack)clip.Tracks[0]).Keys;
        Assert.Equal(0.8f, keys[1].Time, 4);

        TimelineOps.Edit(doc, player, _ => TimelineOps.SetEase(clip, [(0, 0)], Ease.OutBack));
        Assert.Equal(Ease.OutBack, keys[0].Ease);

        TimelineOps.Edit(doc, player, _ => TimelineOps.DeleteKeys(clip, [(0, 2)]));
        Assert.Equal(2, keys.Count);

        Assert.True(doc.Undo.Undo() && doc.Undo.Undo() && doc.Undo.Undo());
        Assert.Equal(start, TimelineOps.ClipsJson(player));
        doc.Undo.Redo();
        Assert.Equal(0.8f, ((PropertyTrack)player.GetClip("c")!.Tracks[0]).Keys[1].Time, 4);
    }

    [Fact]
    public void KeyDragMovingPastNeighboursResortsKeys()
    {
        var clip = new AnimationClip("c");
        clip.Tracks.Add(new PropertyTrack("", "z", TrackValueKind.Float).Key(0, 0f).Key(1, 1f).Key(2, 2f));
        TimelineOps.MoveKeys(clip, [(0, 0)], 1.5f, 10);
        var keys = ((PropertyTrack)clip.Tracks[0]).Keys;
        Assert.Equal([1f, 1.5f, 2f], keys.Select(k => k.Time));
        Assert.Equal(0f, keys[1].Value.X);
    }

    [Fact]
    public void RenameClipKeepsTracksAndOrder()
    {
        var (doc, player, hero) = Setup();
        TimelineOps.Edit(doc, player, p => { TimelineOps.KeyCurrentValue(p, "a", hero, "position", 0); p.Add(new AnimationClip("b")); });
        TimelineOps.Edit(doc, player, p => TimelineOps.RenameClip(p, "a", "intro"));
        Assert.Equal(["intro", "b"], player.Clips.Select(c => c.Name));
        Assert.Single(player.GetClip("intro")!.Tracks);
        doc.Undo.Undo();
        Assert.Equal(["a", "b"], player.Clips.Select(c => c.Name));
    }

    [Fact]
    public void ClipJsonRoundTripsThroughThePlayer()
    {
        var (_, player, hero) = Setup();
        var clip = player.Add(new AnimationClip("x") { Loop = LoopMode.PingPong, LengthOverride = 3 });
        clip.Tracks.Add(new PropertyTrack("Hero", "modulate", TrackValueKind.Color).Key(0, new Vector4(1, 0.5f, 0.25f, 1), Ease.InOutSine).Key(2, Vector4.One));
        clip.Tracks.Add(new PropertyTrack("Hero", "visible", TrackValueKind.Bool).Key(0, 1f).Key(1, 0f));
        string json = TimelineOps.ClipsJson(player);
        var other = new AnimationPlayer();
        NodeState.LoadProps(other, "{\"clips\":" + json + "}", null);
        Assert.Equal(json, TimelineOps.ClipsJson(other));
        _ = hero;
    }

    [Fact]
    public void SessionKeysBonesAtThePlayhead()
    {
        var (doc, player, _) = Setup();
        var sk = doc.Root.AddChild(new Skeleton2D("Robot"));
        sk.AddBone("Hip", null, Vector2.Zero, 0, 10);
        sk.AddBone("Arm", "Hip", new Vector2(10, 0), 0.5f, 8);
        var ctx = new EditorContext();
        ctx.AddDocument(doc);
        ctx.Selection.Set(sk);
        var session = new AnimationSession();
        session.Resolve(ctx);
        session.Time = 0.25f;
        Assert.Same(player, session.Player);
        Assert.True(session.Key(ctx, sk, "bone:Arm:rotation"));
        var track = (PropertyTrack)player.GetClip("pose")!.Tracks.Single();
        Assert.Equal("Robot", track.NodePath);
        Assert.Equal(0.25f, track.Keys[0].Time);
        Assert.Equal(0.5f, track.Keys[0].Value.X);
    }
}

public class StateMachineModelTests
{
    private static AnimatedSprite2D Sprite()
    {
        var sheet = new Texture2D(32, 16);
        var s = new AnimatedSprite2D("Slime");
        s.Animator.Add(new SpriteAnimation("idle", [new(sheet, new RectI(0, 0, 16, 16))]));
        s.Animator.Add(new SpriteAnimation("run", [new(sheet, new RectI(16, 0, 16, 16))]));
        return s;
    }

    [Fact]
    public void ModelRoundTripsThroughCoreJsonAndLayoutMeta()
    {
        EditorNodes.Register();
        var sprite = Sprite();
        var doc = new SceneDocument(sprite, new AssetManager());
        var before = StateMachineModel.From(sprite);
        var m = StateMachineModel.From(sprite);
        m.States.Add(new StateMachineModel.State { Name = "Idle", Clip = "idle" });
        m.States.Add(new StateMachineModel.State { Name = "Run", Clip = "run", BlendParam = "speed", Blend = [(0, "idle"), (2, "run")] });
        m.Transitions.Add(new StateMachineModel.Transition { From = "Idle", To = "Run", Conditions = [new("speed", CompareOp.Greater, 0.1f)] });
        m.Transitions.Add(new StateMachineModel.Transition { To = "Idle", Exit = 1, Conditions = [new("reset", CompareOp.Trigger)] });
        m.Parameters.Add(("speed", 0));
        m.AutoLayout();
        Assert.True(m.Commit(doc, sprite, before, "Build"));

        Assert.Equal(["Idle", "Run"], sprite.StateMachine!.States.Select(s => s.Name));
        Assert.True(sprite.Meta.ContainsKey(StateMachineModel.LayoutMeta));
        var again = StateMachineModel.From(sprite);
        Assert.Equal(m.ToJson(), again.ToJson());
        Assert.Equal(m.LayoutString(), again.LayoutString());

        // Through a full scene save/load as well.
        var copy = new PackedScene(PackedScene.Serialize(sprite)).Instantiate<AnimatedSprite2D>();
        Assert.Equal(m.ToJson(), StateMachineModel.From(copy).ToJson());
        Assert.Equal(m.LayoutString(), StateMachineModel.From(copy).LayoutString());

        doc.Undo.Undo();
        Assert.Null(sprite.StateMachine);
        Assert.False(sprite.Meta.ContainsKey(StateMachineModel.LayoutMeta));
    }

    [Fact]
    public void RenamingAndRemovingStatesUpdatesTransitions()
    {
        var m = new StateMachineModel();
        m.States.Add(new StateMachineModel.State { Name = "A" });
        m.States.Add(new StateMachineModel.State { Name = "B" });
        m.Transitions.Add(new StateMachineModel.Transition { From = "A", To = "B" });
        m.Transitions.Add(new StateMachineModel.Transition { From = "B", To = "A" });
        m.RenameState("A", "Start");
        Assert.Equal("Start", m.Transitions[0].From);
        Assert.Equal("Start", m.Transitions[1].To);
        m.RemoveState("B");
        Assert.Empty(m.Transitions);
        Assert.Equal("null", new StateMachineModel().ToJson());
    }

    [Fact]
    public void SpriteFramesModelEditsAreUndoable()
    {
        var sprite = Sprite();
        var doc = new SceneDocument(sprite, new AssetManager());
        string start = TileEditCommands.Get(sprite, "animations", "[]");
        var m = SpriteFramesModel.From(sprite);
        var run = m.Get("run")!;
        run.Frames.Add(new RectI(0, 0, 16, 16));
        run.Durations.Add(0.3f);
        run.Events[1] = "step";
        Assert.True(m.Commit(doc, sprite, "Add frame"));
        Assert.Equal(2, sprite.Animator.Library["run"].Frames.Length);
        Assert.Equal("step", sprite.Animator.Library["run"].Events[1]);
        Assert.Equal(0.3f, sprite.Animator.Library["run"].Durations[1]);
        doc.Undo.Undo();
        Assert.Equal(start, TileEditCommands.Get(sprite, "animations", "[]"));
    }
}

public class BoneTests
{
    [Theory]
    [InlineData(15f, 5f, true)]
    [InlineData(10f, -8f, false)]
    [InlineData(3f, 12f, true)]
    public void TwoBoneIkReachesReachableTargets(float tx, float ty, bool bend)
    {
        var root = new Vector2(1, 2);
        var target = root + new Vector2(tx, ty);
        var (a1, a2) = TwoBoneIK.Solve(root, 10, 8, target, bend);
        var end = root + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * 10 + new Vector2(MathF.Cos(a2), MathF.Sin(a2)) * 8;
        Assert.True(Vector2.Distance(end, target) < 0.01f, $"end {end} target {target}");
    }

    [Fact]
    public void TwoBoneIkPointsAtUnreachableTargets()
    {
        var (a1, a2) = TwoBoneIK.Solve(Vector2.Zero, 10, 8, new Vector2(0, 100), true);
        Assert.Equal(MathF.PI / 2, a1, 2);
        Assert.Equal(MathF.PI / 2, a2, 2);
    }

    [Fact]
    public void PoseCommandUndoesAndInPlaceReloadKeepsBones()
    {
        EditorNodes.Register();
        var root = new Node2D("Level");
        var sk = root.AddChild(new Skeleton2D("Robot"));
        sk.AddBone("Hip", null, Vector2.Zero, 0, 10);
        var arm = sk.AddBone("Arm", "Hip", new Vector2(10, 0), 0.5f, 8);
        var doc = new SceneDocument(root, new AssetManager());
        var before = BonePoseCommand.Capture(sk);
        arm.Rotation = 1.25f;
        sk.Bones[0].Position = new Vector2(3, 4);
        var cmd = new BonePoseCommand(doc, sk, before, "Rotate bone");
        doc.Undo.Push(cmd);
        doc.Undo.Undo();
        Assert.Equal(0.5f, arm.Rotation);
        Assert.Equal(Vector2.Zero, sk.Bones[0].Position);
        doc.Undo.Redo();
        Assert.Equal(1.25f, arm.Rotation);

        // An inspector edit reloads the skeleton's props; bones with the same shape are updated in place.
        EditorOps.SetProperty(doc, sk, "drawBones", "true");
        Assert.Same(arm, sk.Bones[1]);
        Assert.Equal(1.25f, arm.Rotation);
    }
}

public class MigrationTests
{
    [Fact]
    public void OldInterimTypeNamesStillLoad()
    {
        EditorNodes.Register();
        const string json = """
        {"type":"Node2D","name":"L","props":{},"children":[
          {"type":"TileMapLayer2D","name":"G","props":{"tileSize":[16,16],"cells":[0,0,2,1],"tiles":[3,4]}},
          {"type":"PointLightNode2D","name":"T","props":{"color":"#FFB347FF","intensity":1.5,"radius":120}},
          {"type":"LightingEnvironment2D","name":"E","props":{"ambient":"#4A4680FF"}}]}
        """;
        var root = new PackedScene(json).Instantiate();
        var map = Assert.IsAssignableFrom<TileMapNode>(root.Children[0]);
        Assert.Equal(4, map.Map.GetTile(1, 0));
        var light = Assert.IsAssignableFrom<LightNode2D>(root.Children[1]);
        Assert.Equal(120f, ((Graphics.Lighting.PointLight2D)light.Light).Radius);
        Assert.IsType<LightingEnvironment2D>(root.Children[2]);
        Assert.DoesNotContain("TileMapLayer2D", EditorOps.AddableTypes());
        Assert.Contains("TileMapNode", EditorOps.AddableTypes());
    }

    [Fact]
    public void SampleProjectSceneLoadsWithCoreTypes()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "tools", "Blitz.Net.Editor", "SampleProject"))) dir = Path.GetDirectoryName(dir);
        if (dir == null) return; // not running from the repo
        var project = Path.Combine(dir, "tools", "Blitz.Net.Editor", "SampleProject");
        var assets = new AssetManager().AddDirectory(project);
        string json = File.ReadAllText(Path.Combine(project, "scenes", "main.scene.json"));
        Assert.DoesNotContain("TileMapLayer2D", json);
        Assert.DoesNotContain("PointLightNode2D", json);
        var root = new PackedScene(json).Instantiate(assets);
        var ground = root.FindChild<TileMapNode>("Ground")!;
        Assert.Equal(32, ground.Map.TileSet.Count);
        Assert.Equal(17 + 2, ground.Map.GetTile(26, 10)); // island bottom-left end: only E is terrain
        Assert.Equal(17 + 1 + 2 + 8, ground.Map.GetTile(27, 10)); // N, E and W
        Assert.NotNull(root.FindChild<AnimatedSprite2D>("Slime")!.StateMachine);
        Assert.Equal(10, root.FindChild<Skeleton2D>("Robot")!.Bones.Count);
        Assert.Equal(2, root.FindChild<AnimationPlayer>()!.Clips.Count);
    }
}

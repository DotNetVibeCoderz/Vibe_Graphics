// These tests deliberately exercise the [Obsolete] compatibility node types.
#pragma warning disable CS0618
using System.Numerics;
using Blitz.Net.Assets;
using Blitz.Net.Editor.Nodes;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Xunit;

namespace Blitz.Net.Editor.Tests;

internal static class Fixtures
{
    public static AssetManager Assets()
    {
        var am = new AssetManager();
        var tex = new Texture2D(32, 16);
        tex.Clear(Color.Red);
        am.Add("sprites/box.png", tex);
        return am;
    }

    public static SceneDocument Scene()
    {
        EditorNodes.Register();
        var root = new Node2D("Level");
        root.AddChild(new LightingEnvironment2D("Environment"));
        var player = root.AddChild(new Sprite2D("Player") { Position = new Vector2(10, 20) });
        player.AddChild(new Label("hi") { Position = new Vector2(0, -12) }).Name = "Tag";
        root.AddChild(new ColorRect("Floor") { Size = new Vector2(100, 8), Position = new Vector2(0, 100), Color = Color.Green });
        root.AddChild(new PointLightNode2D("Torch") { Position = new Vector2(50, 50) });
        var doc = new SceneDocument(root, Assets());
        // Give the sprite a texture through Load so it saves a texture path.
        NodeState.SetProperty(player, "texture", "\"sprites/box.png\"", doc.Assets);
        return doc;
    }
}

public class UndoRedoTests
{
    [Fact]
    public void UndoRedoSequenceRoundTripsSceneJsonExactly()
    {
        var doc = Fixtures.Scene();
        var states = new List<string> { doc.Serialize() };
        void Snap() => states.Add(doc.Serialize());

        var player = doc.Root.Children[1];
        EditorOps.SetProperty(doc, player, "position", "[42,-7.5]"); Snap();
        EditorOps.SetProperty(doc, player, "rotation", "0.5"); Snap();        // absent key (default) -> set
        EditorOps.SetProperty(doc, player, "modulate", "\"#FF8000C0\""); Snap();
        var tag = player.Children[0];
        EditorOps.SetProperty(doc, tag, "text", "\"Hello, editor\""); Snap();

        var floor = (Node2D)doc.Root.Children[2];
        var before = NodeTransform.Of(floor);
        floor.Position += new Vector2(5, 5); floor.Rotation = 0.25f;          // a "gizmo drag"
        doc.Undo.Push(new TransformCommand(doc, "Move", [(floor, before)])); Snap();

        EditorOps.AddNode(doc, doc.Root, "ColorRect", new Vector2(64, 64)); Snap();
        EditorOps.Duplicate(doc, [player, floor]); Snap();
        EditorOps.Reparent(doc, floor, player); Snap();
        EditorOps.Rename(doc, player, "Hero"); Snap();
        doc.Undo.Execute(new GroupCommand(doc, player, "actors", true)); Snap();
        EditorOps.ToggleLocked(doc, floor); Snap();
        EditorOps.ToggleVisible(doc, (Node2D)doc.Root.Children[3]); Snap();
        EditorOps.Delete(doc, [doc.Root.Children[3], player.Children[0]]); Snap();

        int steps = states.Count - 1;
        Assert.Equal(steps, doc.Undo.History.Count);
        for (int i = steps; i > 0; i--)
        {
            Assert.True(doc.Undo.Undo());
            Assert.Equal(states[i - 1], doc.Serialize());
        }
        Assert.False(doc.Undo.CanUndo);
        for (int i = 1; i <= steps; i++)
        {
            Assert.True(doc.Undo.Redo());
            Assert.Equal(states[i], doc.Serialize());
        }
    }

    [Fact]
    public void ScrubbingWithMergeIdIsOneUndoStep()
    {
        var doc = Fixtures.Scene();
        var floor = doc.Root.Children[2];
        string original = doc.Serialize();
        for (int i = 1; i <= 10; i++) EditorOps.SetProperty(doc, floor, "position", $"[{i},100]", mergeId: 7);
        Assert.Single(doc.Undo.History);
        Assert.Equal(new Vector2(10, 100), ((Node2D)floor).Position);
        doc.Undo.Undo();
        Assert.Equal(original, doc.Serialize());
    }

    [Fact]
    public void DirtyFlagFollowsSavePoint()
    {
        var doc = Fixtures.Scene();
        Assert.False(doc.IsDirty);
        EditorOps.Rename(doc, doc.Root.Children[2], "Ground");
        Assert.True(doc.IsDirty);
        doc.Undo.MarkSaved();
        Assert.False(doc.IsDirty);
        doc.Undo.Undo();
        Assert.True(doc.IsDirty);
        doc.Undo.Redo();
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void ReparentKeepsGlobalPositionAndUndoRestoresLocal()
    {
        var doc = Fixtures.Scene();
        var player = (Node2D)doc.Root.Children[1];
        var floor = (Node2D)doc.Root.Children[2];
        var global = floor.GlobalPosition;
        string before = doc.Serialize();
        EditorOps.Reparent(doc, floor, player);
        Assert.Same(player, floor.Parent);
        Assert.True(Vector2.Distance(global, floor.GlobalPosition) < 1e-3f);
        doc.Undo.Undo();
        Assert.Equal(before, doc.Serialize());
    }

    [Fact]
    public void SceneSnapshotCommandUndoesBulkEdits()
    {
        var doc = Fixtures.Scene();
        string before = doc.Serialize();
        var snap = new SceneSnapshotCommand(doc, "Bulk");
        foreach (var n in doc.Root.FindChildren<Node2D>()) n.Position += new Vector2(1, 1);
        snap.Commit();
        string after = doc.Serialize();
        doc.Undo.Undo();
        Assert.Equal(before, doc.Serialize());
        doc.Undo.Redo();
        Assert.Equal(after, doc.Serialize());
    }
}

public class InspectorTests
{
    [Fact]
    public void FieldsIncludeDefaultsWithTypedKinds()
    {
        var doc = Fixtures.Scene();
        var fields = InspectorSchema.GetFields(doc.Root.Children[1]);
        var byKey = fields.ToDictionary(f => f.Key);
        Assert.Equal(FieldKind.Vector2, byKey["position"].Kind);
        Assert.Equal(FieldKind.Angle, byKey["rotation"].Kind);
        Assert.True(byKey["rotation"].IsDefault);
        Assert.Equal("0", byKey["rotation"].ValueJson);
        Assert.Equal(FieldKind.Color, byKey["modulate"].Kind);
        Assert.Equal(FieldKind.AssetPath, byKey["texture"].Kind);
        Assert.Equal(FieldKind.Bool, byKey["flipH"].Kind);
        Assert.Equal("\"sprites/box.png\"", byKey["texture"].ValueJson);
    }

    [Fact]
    public void FieldEditWritesNodeStateThroughLoad()
    {
        var doc = Fixtures.Scene();
        var player = (Sprite2D)doc.Root.Children[1];
        var label = (Label)player.Children[0];
        var rect = (ColorRect)doc.Root.Children[2];
        var torch = (PointLightNode2D)doc.Root.Children[3];

        EditorOps.SetProperty(doc, label, "text", "\"Score 10\"");
        EditorOps.SetProperty(doc, label, "fontScale", "2");
        EditorOps.SetProperty(doc, rect, "color", "\"#102030FF\"");
        EditorOps.SetProperty(doc, rect, "size", "[64,12]");
        EditorOps.SetProperty(doc, player, "flipH", "true");
        EditorOps.SetProperty(doc, player, "region", "[0,0,16,16]");
        EditorOps.SetProperty(doc, player, "z", "3");
        EditorOps.SetProperty(doc, torch, "radius", "90");

        Assert.Equal("Score 10", label.Text);
        Assert.Equal(2f, label.FontScale);
        Assert.Equal(new Color(0x10, 0x20, 0x30), rect.Color);
        Assert.Equal(new Vector2(64, 12), rect.Size);
        Assert.True(player.FlipH);
        Assert.Equal(new RectI(0, 0, 16, 16), player.Region!.Value.Source);
        Assert.Equal(3, player.ZIndex);
        Assert.Equal(90f, torch.Point.Radius);
        // Unrelated state survives a single-field edit.
        Assert.Equal("sprites/box.png", player.TexturePath);
        Assert.Equal(new Vector2(10, 20), player.Position);
    }

    [Fact]
    public void UnhintedKeysAreInferred()
    {
        using var d = System.Text.Json.JsonDocument.Parse("""{"a":true,"b":1.5,"c":"#FF00FF","d":[1,2],"e":[1,2,3,4],"f":{"x":1},"g":"text"}""");
        var r = d.RootElement;
        Assert.Equal(FieldKind.Bool, InspectorSchema.Infer(r.GetProperty("a")));
        Assert.Equal(FieldKind.Float, InspectorSchema.Infer(r.GetProperty("b")));
        Assert.Equal(FieldKind.Color, InspectorSchema.Infer(r.GetProperty("c")));
        Assert.Equal(FieldKind.Vector2, InspectorSchema.Infer(r.GetProperty("d")));
        Assert.Equal(FieldKind.RectI, InspectorSchema.Infer(r.GetProperty("e")));
        Assert.Equal(FieldKind.Json, InspectorSchema.Infer(r.GetProperty("f")));
        Assert.Equal(FieldKind.String, InspectorSchema.Infer(r.GetProperty("g")));
        Assert.Equal("Font scale", InspectorSchema.Humanize("fontScale"));
    }

    [Fact]
    public void TileLayerRoundTripsThroughJson()
    {
        EditorNodes.Register();
        var layer = new TileMapLayer2D("Ground");
        layer.Map.SetTile(-2, 3, 5);
        layer.Map.SetTile(4, 3, 2);
        string json = PackedScene.Serialize(layer);
        var copy = new PackedScene(json).Instantiate<TileMapLayer2D>();
        Assert.Equal(5, copy.Map.GetTile(-2, 3));
        Assert.Equal(2, copy.Map.GetTile(4, 3));
        Assert.Equal(0, copy.Map.GetTile(0, 3));
        Assert.Equal(json, PackedScene.Serialize(copy));
    }
}

public class PrefabTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "blitz-editor-tests-" + Guid.NewGuid().ToString("N"));

    public PrefabTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private SceneDocument ProjectScene()
    {
        var am = Fixtures.Assets().AddDirectory(_dir);
        var root = new Node2D("Level");
        var crate = root.AddChild(new Node2D("Crate") { Position = new Vector2(100, 40), Rotation = 0.5f });
        crate.AddChild(new ColorRect("Body") { Size = new Vector2(16, 16), Color = Color.Orange });
        crate.AddChild(new Label("box") { Position = new Vector2(0, -10) }).Name = "Caption";
        return new SceneDocument(root, am) { AssetRoot = _dir };
    }

    [Fact]
    public void SaveBranchAsPrefabWritesFileAndInstancesIt()
    {
        var doc = ProjectScene();
        var crate = doc.Root.Children[0];
        string before = doc.Serialize();
        string file = Path.Combine(_dir, "prefabs", "crate.scene.json");
        var inst = EditorOps.SaveBranchAsPrefab(doc, crate, file, "prefabs/crate.scene.json");

        Assert.True(File.Exists(file));
        var prefabRoot = new PackedScene(File.ReadAllText(file)).Instantiate<Node2D>();
        Assert.Equal(Vector2.Zero, prefabRoot.Position);                 // transform moved onto the instance
        Assert.Equal(2, prefabRoot.Children.Count);

        Assert.Equal("prefabs/crate.scene.json", inst.ScenePath);
        Assert.Equal(new Vector2(100, 40), inst.Position);
        Assert.Equal(0.5f, inst.Rotation);
        var content = Assert.Single(inst.Children);
        Assert.Equal("Crate", content.Name);
        Assert.Equal(2, content.Children.Count);

        // Saving and reopening the scene instantiates the prefab again.
        string scenePath = Path.Combine(_dir, "level.scene.json");
        doc.Save(scenePath);
        var reopened = SceneDocument.Open(scenePath, Fixtures.Assets().AddDirectory(_dir), _dir);
        var si = Assert.IsType<SceneInstance>(reopened.Root.Children[0]);
        Assert.Equal("Body", si.Children[0].Children[0].Name);

        doc.Undo.Undo();
        Assert.Equal(before, doc.Serialize());
    }

    [Fact]
    public void ApplyAndRevertPrefabInstance()
    {
        var doc = ProjectScene();
        string file = Path.Combine(_dir, "crate.scene.json");
        var a = EditorOps.SaveBranchAsPrefab(doc, doc.Root.Children[0], file, "crate.scene.json");
        var b = (SceneInstance)EditorOps.AddInstance(doc, doc.Root, "crate.scene.json", new Vector2(200, 40));
        Assert.Equal(2, b.Children[0].Children.Count);

        // Edit inside instance A, revert, then edit again and apply: instance B picks it up.
        var caption = (Label)a.Children[0].Children[1];
        caption.Text = "edited";
        EditorOps.RevertInstance(doc, a);
        Assert.Equal("box", ((Label)a.Children[0].Children[1]).Text);
        doc.Undo.Undo();
        Assert.Equal("edited", ((Label)a.Children[0].Children[1]).Text);

        EditorOps.ApplyToPrefab(doc, a, file);
        Assert.Contains("edited", File.ReadAllText(file));
        Assert.Equal("edited", ((Label)b.Children[0].Children[1]).Text);
        doc.Undo.Undo();
        Assert.DoesNotContain("edited", File.ReadAllText(file));
        Assert.Equal("box", ((Label)b.Children[0].Children[1]).Text);
    }

    [Fact]
    public void ProjectClassifiesAssets()
    {
        File.WriteAllText(Path.Combine(_dir, EditorProject.FileName), """{ "name": "Demo", "mainScene": "main.scene.json", "width": 320, "height": 180 }""");
        File.WriteAllText(Path.Combine(_dir, "main.scene.json"), """{"type":"Node2D","name":"Main","props":{}}""");
        var tex = new Texture2D(4, 4); tex.SavePng(Path.Combine(_dir, "atlas.png"));
        File.WriteAllText(Path.Combine(_dir, "atlas.json"), "{}");
        File.WriteAllBytes(Path.Combine(_dir, "jump.wav"), [0]);
        var p = EditorProject.Open(_dir);
        Assert.Equal("Demo", p.Name);
        Assert.Equal(320, p.Settings.Width);
        var kinds = p.EnumerateAssets().ToDictionary(e => e.Path, e => e.Kind);
        Assert.Equal(AssetKind.Scene, kinds["main.scene.json"]);
        Assert.Equal(AssetKind.Image, kinds["atlas.png"]);
        Assert.Equal(AssetKind.Atlas, kinds["atlas.json"]);
        Assert.Equal(AssetKind.Audio, kinds["jump.wav"]);
    }
}

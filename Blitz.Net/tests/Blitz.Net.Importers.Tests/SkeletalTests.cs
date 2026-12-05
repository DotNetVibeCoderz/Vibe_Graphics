using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Assets;
using Blitz.Net.Graphics;
using Blitz.Net.Importers.Aseprite;
using Blitz.Net.Importers.Skeletal;
using Blitz.Net.Importers.Tiled;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Tests;

public class SkeletalTests
{
    private static RigData Knight() => SpineImporter.Load(TestAssets.Get("knight.json"));
    private static RigData Owl() => DragonBonesImporter.Load(TestAssets.Get("owlbot_ske.json"));

    private static int Opaque(RigSkeleton s, int size = 200)
    {
        var target = new Texture2D(size, size);
        var batch = new SpriteBatch { ParallelThreshold = int.MaxValue };
        batch.Begin(target);
        s.Draw(batch);
        batch.End();
        return target.Pixels.Count(p => p >> 24 != 0);
    }

    // ------------------------------------------------------------------ curves and helpers

    [Fact]
    public void CurvesEvaluate()
    {
        Assert.Equal(0.25f, RigCurve.Linear.Evaluate(0.25f));
        Assert.Equal(0f, RigCurve.Stepped.Evaluate(0.99f));
        Assert.Equal(1f, RigCurve.Stepped.Evaluate(1f));
        var linearBezier = RigCurve.Bezier(1 / 3f, 1 / 3f, 2 / 3f, 2 / 3f);
        Assert.Equal(0.4f, linearBezier.Evaluate(0.4f), 3);
        var easeIn = RigCurve.Bezier(0.42f, 0, 1, 1);
        Assert.True(easeIn.Evaluate(0.3f) < 0.3f);
        float prev = 0;
        for (int i = 1; i <= 10; i++) { float v = easeIn.Evaluate(i / 10f); Assert.True(v >= prev); prev = v; }
    }

    [Fact]
    public void DrawOrderOffsetsFollowTheDocumentedAlgorithm()
    {
        Assert.Equal([0, 1, 2, 3, 4], RigDrawOrderTimeline.FromOffsets(5, []));
        Assert.Equal([0, 3, 1, 2, 4], RigDrawOrderTimeline.FromOffsets(5, [(3, -2)]));
        Assert.Equal([1, 2, 0, 3, 4], RigDrawOrderTimeline.FromOffsets(5, [(0, 2)]));
    }

    [Fact]
    public void ParsesSpineAtlasInOldFormatWithRotationAndOffsets()
    {
        var page = new Texture2D(16, 16);
        // A 4x2 image (red left column) packed rotated: it occupies 2x4 pixels at (8, 0).
        for (int y = 0; y < 4; y++) for (int x = 0; x < 2; x++) page.SetPixel(8 + x, y, Color.Blue);
        for (int x = 0; x < 2; x++) page.SetPixel(8 + x, 3, new Color(255, 0, 0)); // after CCW packing the left column ends at the bottom
        const string text = """

            page.png
            size: 16,16
            format: RGBA8888
            filter: Linear,Linear
            repeat: none
            plain
              rotate: false
              xy: 0, 0
              size: 6, 5
              orig: 8, 8
              offset: 1, 2
              index: -1
            turned
              rotate: true
              xy: 8, 0
              size: 4, 2
              orig: 4, 2
              offset: 0, 0
              index: -1
            """;
        var atlas = RigAtlas.ParseSpineAtlas(text, _ => page);
        var plain = atlas.Regions["plain"];
        Assert.Equal(new RectI(0, 0, 6, 5), plain.Region.Source);
        Assert.Equal(new Vector2(8, 8), plain.OriginalSize);
        Assert.Equal(new Vector2(1, 8 - 5 - 2), plain.PackedOffset);
        var turned = atlas.Regions["turned"].Region;
        Assert.Equal(4, turned.Width);
        Assert.Equal(2, turned.Height);
        Assert.Equal(new Color(255, 0, 0).Premultiplied(), TestAssets.Pixel(turned, 0, 0));
        Assert.Equal(Color.Blue.Premultiplied(), TestAssets.Pixel(turned, 3, 0));
    }

    // ------------------------------------------------------------------ Spine

    [Fact]
    public void ImportsSpineSkeletonData()
    {
        var d = Knight();
        Assert.Equal("spine", d.Format);
        Assert.StartsWith("4.", d.Version);
        Assert.Equal(13, d.Bones.Count);
        var hip = d.FindBone("hip")!;
        Assert.Equal(-44f, hip.Y);                         // y flipped to y-down
        Assert.Equal(-90f, d.FindBone("torso")!.Rotation); // CCW → CW
        Assert.Equal(13, d.Slots.Count);
        var aura = d.Slots[d.SlotIndex("aura")];
        Assert.Equal(BlendMode.Additive, aura.Blend);
        Assert.Equal(0x66, aura.Color.A);
        Assert.Equal(["default", "gold"], d.Skins.Select(s => s.Name));
        Assert.Equal("torso-gold", d.FindSkin("gold")!.Get(d.SlotIndex("torso"), "torso")!.Path);
        Assert.Equal(["idle", "walk", "attack"], d.Animations.Keys);
        Assert.Equal(1f, d.Animations["walk"].Duration, 3);
        Assert.Equal(2, d.Animations["walk"].Events.Count);
        Assert.Equal("slash", d.Animations["attack"].Events.Single().String);
        Assert.Equal(1, d.Animations["walk"].Events[0].Int); // default from the event definition
        var cape = d.DefaultSkin!.Get(d.SlotIndex("cape"), "cape")!;
        Assert.True(cape.FromMesh);
        Assert.NotNull(cape.Override);
        Assert.Contains(d.Warnings, w => w.Contains("Mesh"));
    }

    [Fact]
    public void SpineSetupPoseWorldTransforms()
    {
        var s = new RigSkeleton(Knight()) { Position = new Vector2(100, 200) };
        Assert.Equal(new Vector2(100, 156), s.GetBonePosition("hip"));
        var head = s.GetBonePosition("head"); // torso points up 34 px from the hip
        Assert.Equal(100, head.X, 2);
        Assert.Equal(122, head.Y, 2);
        var shin = s.GetBonePosition("shin-front"); // legs point down: hip.y + 21
        Assert.Equal(106, shin.X, 2);
        Assert.Equal(177, shin.Y, 2);
        // Mesh fit: the cape's first vertex (32, 4) in torso space maps to region pixel (0, 0).
        var d = s.Data;
        var cape = d.DefaultSkin!.Get(d.SlotIndex("cape"), "cape")!;
        var corner = Vector2.Transform(Vector2.Zero, cape.LocalMatrix);
        // The cape quad is not an exact parallelogram, so the least-squares fit lands within a pixel or two.
        Assert.InRange(corner.X, 30f, 34f);
        Assert.InRange(corner.Y, -6f, -2f);
    }

    [Fact]
    public void SpineTimelinesApplyRelativeToSetup()
    {
        var s = new RigSkeleton(Knight());
        var d = s.Data;
        int legFront = d.BoneIndex("leg-front");
        s.Apply("walk", 0.5f);
        Assert.Equal(90 + 28, s.Pose[legFront].Rotation, 2);  // setup 90 (down) + key −(−28)
        Assert.Equal((90 + 28) * MathB.Deg2Rad, s.Bones[legFront].Rotation, 3);
        s.Apply("walk", 0.25f);
        Assert.Equal(-44 - 3, s.Pose[d.BoneIndex("hip")].Y, 2); // translate y = 3 (up) at 0.25
        // Bezier ease: halfway between keys is close to, but not exactly, linear.
        s.Apply("walk", 0.125f);
        float mid = s.Pose[d.BoneIndex("hip")].Y;
        Assert.InRange(mid, -47f, -44f);

        s.Apply("idle", 1.45f);
        Assert.Equal("head-blink", s.SlotAttachments[d.SlotIndex("head")]!.Name);
        s.Apply("idle", 1.6f);
        Assert.Equal("head", s.SlotAttachments[d.SlotIndex("head")]!.Name);
        s.Apply("idle", 1f);
        var aura = s.SlotColors[d.SlotIndex("aura")];
        Assert.InRange(aura.R, 0x5d, 0x5f);
        Assert.InRange(aura.A, 0x98, 0x9a);

        s.Apply("attack", 0.28f);
        Assert.Equal(d.SlotIndex("sword"), s.DrawOrder[1]);
        Assert.Equal(-180 - 150, s.Pose[d.BoneIndex("arm-front")].Rotation, 2); // setup −180 + stepped key −150 holds
        s.Apply("attack", 0.4f);
        Assert.Equal(Enumerable.Range(0, d.Slots.Count), s.DrawOrder);
        Assert.NotEqual(0, s.Pose[d.BoneIndex("head")].ShearX);
    }

    [Fact]
    public void SpineClipsPlayThroughAnimationPlayerAndRaiseEvents()
    {
        var s = new RigSkeleton(Knight());
        var events = new List<string>();
        s.EventFired += e => events.Add(e.Name);
        var player = s.CreatePlayer("walk");
        Assert.Equal(3, player.Current is null ? 0 : 3);
        player.Advance(0.6f);
        Assert.Equal(["footstep"], events);
        Assert.Equal(LoopMode.Loop, player.Current!.Loop);
        player.Play("attack");
        player.Advance(0.4f);
        Assert.Contains("hit", events);
    }

    [Fact]
    public void SpineSkinsSwitchAttachments()
    {
        var s = new RigSkeleton(Knight());
        int torso = s.Data.SlotIndex("torso");
        Assert.Equal("torso", s.SlotAttachments[torso]!.Path);
        s.SetSkin("gold");
        Assert.Equal("torso-gold", s.SlotAttachments[torso]!.Path);
        Assert.Equal("head", s.SlotAttachments[s.Data.SlotIndex("head")]!.Path); // falls back to the default skin
        Assert.Throws<KeyNotFoundException>(() => s.SetSkin("nope"));
    }

    [Fact]
    public void SpineSkeletonRendersWithoutAllocatingPerFrame()
    {
        var s = new RigSkeleton(Knight()) { Position = new Vector2(100, 150) };
        Assert.True(Opaque(s) > 1500);
        var bounds = s.GetBounds()!.Value;
        Assert.InRange(bounds.Height, 80, 140);
        var target = new Texture2D(200, 200);
        var batch = new SpriteBatch { ParallelThreshold = int.MaxValue };
        batch.Begin(target); s.Draw(batch); batch.End();
        // Measure the rig's own work (posing + recording draws); rasterization is the core batch's business.
        batch.Begin(target);
        s.Apply("walk", 0.05f); s.Draw(batch);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) { s.Apply("walk", i * 0.1f); s.Draw(batch); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        batch.End();
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Spine3xCurveSyntaxIsAccepted()
    {
        var atlas = new RigAtlas();
        atlas.Add("img", new Texture2D(4, 4));
        const string json = """
            { "skeleton": { "spine": "3.8.99" },
              "bones": [ { "name": "root" } ],
              "slots": [ { "name": "s", "bone": "root", "attachment": "img" } ],
              "skins": { "default": { "s": { "img": { "width": 4, "height": 4 } } } },
              "animations": { "a": { "bones": { "root": { "rotate": [ { "time": 0, "angle": 0, "curve": 0.5, "c2": 0, "c3": 0.5, "c4": 1 }, { "time": 1, "angle": 90 } ] } } } } }
            """;
        var d = SpineImporter.Parse(json, atlas);
        var s = new RigSkeleton(d);
        s.Apply("a", 0.5f);
        Assert.Equal(-45, s.Pose[0].Rotation, 1);
        s.Apply("a", 0.2f);
        Assert.True(s.Pose[0].Rotation > -18); // eased: slower than linear at the start
        Assert.NotNull(s.SlotAttachments[0]);
    }

    // ------------------------------------------------------------------ DragonBones

    [Fact]
    public void ImportsDragonBonesArmature()
    {
        var d = Owl();
        Assert.Equal("dragonbones", d.Format);
        Assert.Equal("owlbot", d.Name);
        Assert.Equal(24f, d.FrameRate);
        Assert.Equal(8, d.Bones.Count);
        Assert.Equal(7, d.Slots.Count);
        var eyes = d.Slots[d.SlotIndex("eyes")];
        Assert.Equal(["eyes", "eyes-closed"], eyes.DisplayList);
        Assert.Equal("eyes", eyes.Attachment);
        Assert.InRange(d.Slots[d.SlotIndex("wing-back")].Color.R, 190, 192); // rM 75 %
        var body = d.DefaultSkin!.Get(d.SlotIndex("body"), "body")!;
        Assert.NotEqual(Vector2.Zero, body.PackedOffset); // trimmed sub-texture keeps its frame offset
        Assert.Equal(new Vector2(52, 48), body.OriginalSize);
        var wingBack = d.DefaultSkin.Get(d.SlotIndex("wing-back"), "wing")!;
        Assert.Equal(-1, wingBack.ScaleX);
        Assert.Equal(0.5f, d.Animations["fly"].Duration, 3);
        Assert.Equal(0, d.Animations["fly"].PlayTimes);
        Assert.Equal(2f, d.Animations["idle"].Duration, 3);
        Assert.Equal("beep", d.Animations["idle"].Events.Single().Name);
        Assert.Equal(1f, d.Animations["idle"].Events[0].Time, 3);
    }

    [Fact]
    public void DragonBonesTimelinesApply()
    {
        var s = new RigSkeleton(Owl());
        var d = s.Data;
        s.Apply("idle", 37.5f / 24f);
        Assert.Equal("eyes-closed", s.SlotAttachments[d.SlotIndex("eyes")]!.Name);
        s.Apply("idle", 10f / 24f);
        Assert.Equal("eyes", s.SlotAttachments[d.SlotIndex("eyes")]!.Name);
        s.Apply("idle", 30f / 24f);
        Assert.Equal(5, s.DrawOrder[2]); // antenna moved back three places
        s.Apply("idle", 1f);
        Assert.InRange(s.SlotColors[d.SlotIndex("antenna")].A, 100, 104); // aM 40 %
        s.Apply("fly", 0.25f);
        Assert.Equal(30, s.Pose[d.BoneIndex("wing-front")].Rotation, 2);
        s.Apply("fly", 0.125f);
        Assert.Equal(-2.5f, s.Pose[d.BoneIndex("wing-front")].Rotation, 1); // linear tween between −35 and 30
        Assert.True(Opaque(new RigSkeleton(Owl()) { Position = new Vector2(100, 120) }) > 900);
    }

    [Fact]
    public void DragonBonesRotationTakesTheShortestArc()
    {
        var atlas = new RigAtlas();
        const string json = """
            { "frameRate": 10, "armature": [ { "name": "a", "bone": [ { "name": "root" } ], "slot": [], "skin": [],
              "animation": [ { "name": "spin", "duration": 10, "bone": [ { "name": "root", "rotateFrame": [
                { "duration": 10, "tweenEasing": 0, "rotate": 170 }, { "duration": 0, "rotate": -170 } ] } ] } ] } ] }
            """;
        var s = new RigSkeleton(DragonBonesImporter.Parse(json, atlas));
        s.Apply("spin", 0.5f);
        Assert.Equal(180, s.Pose[0].Rotation, 2);
        s.Apply("spin", 1f);
        Assert.Equal(190, s.Pose[0].Rotation, 2);
    }

    // ------------------------------------------------------------------ AssetManager integration

    [Fact]
    public void AssetManagerLoadsEveryImporter()
    {
        var assets = new AssetManager().AddDirectory(TestAssets.Dir).RegisterImporters();
        var level = assets.Load<TiledImport>("level.tmj");
        Assert.Equal(3, level.TileLayers.Count);
        Assert.Same(level.Map, assets.Load<TiledMap>("level.tmj"));
        var hero = assets.Load<AsepriteSprite>("hero.aseprite");
        Assert.Equal(10, hero.Frames.Length);
        var knight = assets.Load<RigData>("knight.json");
        Assert.Equal("spine", knight.Format);
        var owl = assets.Load<RigData>("owlbot_ske.json");
        Assert.Equal("dragonbones", owl.Format);
    }

    [Fact]
    public void EmbeddedSourceWorksForImporters()
    {
        // The gallery embeds its assets flat; MemorySource stands in for EmbeddedSource here.
        var mem = new MemorySource();
        foreach (var f in Directory.GetFiles(TestAssets.Dir)) mem.Add(Path.GetFileName(f), File.ReadAllBytes(f));
        var assets = new AssetManager().AddSource(mem).RegisterImporters();
        var scene = assets.Load<TiledImport>("level.tmj").BuildScene();
        Assert.Equal(12, scene.FindObjects("coin").Count());
    }
}

using System.Text.Json.Nodes;
using Blitz.Net.Assets;
using Blitz.Net.Modding;

namespace Blitz.Net.Modding.Tests;

public class JsonMergePatchTests
{
    // The examples from RFC 7386, appendix A.
    [Theory]
    [InlineData("""{"a":"b"}""", """{"a":"c"}""", """{"a":"c"}""")]
    [InlineData("""{"a":"b"}""", """{"b":"c"}""", """{"a":"b","b":"c"}""")]
    [InlineData("""{"a":"b"}""", """{"a":null}""", """{}""")]
    [InlineData("""{"a":"b","b":"c"}""", """{"a":null}""", """{"b":"c"}""")]
    [InlineData("""{"a":["b"]}""", """{"a":"c"}""", """{"a":"c"}""")]
    [InlineData("""{"a":"c"}""", """{"a":["b"]}""", """{"a":["b"]}""")]
    [InlineData("""{"a":{"b":"c"}}""", """{"a":{"b":"d","c":null}}""", """{"a":{"b":"d"}}""")]
    [InlineData("""{"a":[{"b":"c"}]}""", """{"a":[1]}""", """{"a":[1]}""")]
    [InlineData("""["a","b"]""", """["c","d"]""", """["c","d"]""")]
    [InlineData("""{"a":"b"}""", """["c"]""", """["c"]""")]
    [InlineData("""{"a":"foo"}""", "null", "null")]
    [InlineData("""{"a":"foo"}""", "\"bar\"", "\"bar\"")]
    [InlineData("""{"e":null}""", """{"a":1}""", """{"e":null,"a":1}""")]
    [InlineData("""[1,2]""", """{"a":"b","c":null}""", """{"a":"b"}""")]
    [InlineData("""{}""", """{"a":{"bb":{"ccc":null}}}""", """{"a":{"bb":{}}}""")]
    public void Rfc7386_Examples(string target, string patch, string expected)
    {
        var result = JsonMergePatch.Apply(JsonNode.Parse(target), JsonNode.Parse(patch));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), result), JsonMergePatch.ToJson(result));
    }

    [Fact]
    public void Create_Produces_A_Patch_That_Round_Trips()
    {
        var a = JsonNode.Parse("""{"goblin":{"hp":20,"speed":60,"loot":["coin"]},"slime":{"hp":5}}""");
        var b = JsonNode.Parse("""{"goblin":{"hp":35,"speed":60,"loot":["coin","gem"]},"bat":{"hp":3}}""");
        var patch = JsonMergePatch.Create(a, b);
        Assert.Equal("""{"slime":null,"goblin":{"hp":35,"loot":["coin","gem"]},"bat":{"hp":3}}""", patch!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(b, JsonMergePatch.Apply(a!.DeepClone(), patch)));
    }
}

public class FileSystemTests
{
    private const string Items = """{ "goblin": { "hp": 20, "speed": 60, "color": "#4CAF50" }, "slime": { "hp": 8, "speed": 30 } }""";

    private static MemorySource BaseGame()
    {
        var b = new MemorySource();
        b.Add("data/items.json", Items);
        b.Add("textures/goblin.png", "base-goblin");
        b.Add("textures/hero.png", "base-hero");
        b.Add("config/anticheat.json", """{ "strict": true }""");
        return b;
    }

    private static ModLayer Layer(string id, params (string, string)[] files) => new(id, TestUtil.Mod(id, files: files), ["content"]);

    [Fact]
    public void Override_And_Patch_Layer_In_Load_Order()
    {
        var vfs = new ModFileSystem { Base = BaseGame() };
        vfs.SetLayers([
            Layer("retexture", ("content/textures/goblin.png", "red-goblin")),
            Layer("rebalance", ("content/data/items.patch.json", """{ "goblin": { "hp": 35 }, "slime": null }""")),
            Layer("speedy", ("content/data/items.patch.json", """{ "goblin": { "speed": 90 }, "bat": { "hp": 3 } }""")),
        ]);
        Assert.Equal("red-goblin", vfs.ReadAllText("textures/goblin.png"));
        Assert.False(vfs.Exists("textures/hero.png"));      // untouched files fall through to the game's sources
        var items = JsonNode.Parse(vfs.ReadAllText("data/items.json"))!;
        Assert.Equal(35, (int)items["goblin"]!["hp"]!);
        Assert.Equal(90, (int)items["goblin"]!["speed"]!);
        Assert.Equal("#4CAF50", (string)items["goblin"]!["color"]!);
        Assert.Null(items["slime"]);
        Assert.Equal(3, (int)items["bat"]!["hp"]!);
        Assert.Equal(["rebalance", "speedy"], vfs.GetContributions("data/items.json").Select(c => c.ModId));
        Assert.All(vfs.GetContributions("data/items.json"), c => Assert.Equal(ModFileOperation.Patch, c.Operation));
        Assert.Empty(vfs.Conflicts);
    }

    [Fact]
    public void Two_Overrides_Conflict_And_The_Last_Wins()
    {
        var vfs = new ModFileSystem { Base = BaseGame() };
        vfs.SetLayers([
            Layer("early-patch", ("content/data/items.patch.json", """{ "goblin": { "hp": 1 } }""")),
            Layer("skin-a", ("content/textures/hero.png", "A"), ("content/data/items.json", """{ "goblin": { "hp": 50 } }""")),
            Layer("skin-b", ("content/textures/hero.png", "B")),
            Layer("late-patch", ("content/data/items.patch.json", """{ "goblin": { "speed": 1 } }""")),
        ]);
        Assert.Equal("B", vfs.ReadAllText("textures/hero.png"));
        var c = Assert.Single(vfs.Conflicts);
        Assert.Equal("textures/hero.png", c.Path);
        Assert.Equal(["skin-a", "skin-b"], c.Mods);
        Assert.Equal("skin-b", c.Winner);
        Assert.Contains(vfs.Diagnostics, d => d.Code == ModCodes.FileConflict && d.Message.Contains("textures/hero.png"));
        // a full replacement discards earlier patches but later ones still apply
        Assert.Contains(vfs.Diagnostics, d => d.Code == ModCodes.FileConflict && d.ModId == "early-patch");
        var items = JsonNode.Parse(vfs.ReadAllText("data/items.json"))!;
        Assert.Equal(50, (int)items["goblin"]!["hp"]!);
        Assert.Equal(1, (int)items["goblin"]!["speed"]!);
    }

    [Fact]
    public void Rules_Merge_And_Lock()
    {
        var vfs = new ModFileSystem { Base = BaseGame() };
        vfs.Rules.Add(new ModFileRule("config/**", ModFileMode.Locked));
        vfs.Rules.Add(new ModFileRule("data/*.json", ModFileMode.MergeJson));
        vfs.SetLayers([
            Layer("cheater", ("content/config/anticheat.json", """{ "strict": false }""")),
            Layer("a", ("content/data/items.json", """{ "goblin": { "hp": 21 } }""")),
            Layer("b", ("content/data/items.json", """{ "slime": { "hp": 9 } }""")),
        ]);
        Assert.False(vfs.Exists("config/anticheat.json"));
        Assert.Contains(vfs.Diagnostics, d => d.Code == ModCodes.LockedFile && d.ModId == "cheater");
        var items = JsonNode.Parse(vfs.ReadAllText("data/items.json"))!;
        Assert.Equal(21, (int)items["goblin"]!["hp"]!);
        Assert.Equal(60, (int)items["goblin"]!["speed"]!);
        Assert.Equal(9, (int)items["slime"]!["hp"]!);
        Assert.Empty(vfs.Conflicts);   // merged files do not conflict
    }

    [Fact]
    public void Broken_Patch_Is_Reported_Not_Thrown()
    {
        var vfs = new ModFileSystem { Base = BaseGame() };
        vfs.SetLayers([Layer("broken", ("content/data/items.patch.json", "{ nope"))]);
        var text = vfs.ReadAllText("data/items.json");
        Assert.Contains("goblin", text);
        Assert.Contains(vfs.Diagnostics, d => d.Code == ModCodes.PatchFailed && d.ModId == "broken");
    }

    [Fact]
    public void Asset_Manager_Resolves_Through_The_Stack()
    {
        var assets = new AssetManager().AddSource(BaseGame());
        Assert.Contains("\"hp\": 20", assets.Load<string>("data/items.json"));
        var vfs = new ModFileSystem();
        vfs.SetLayers([
            Layer("rebalance", ("content/data/items.patch.json", """{ "goblin": { "hp": 99 } }""")),
            Layer("art", ("content/textures/goblin.png", "modded")),
        ]);
        vfs.Mount(assets);
        Assert.Same(vfs, assets.Sources[0]);
        Assert.Equal(99, (int)JsonNode.Parse(assets.Load<string>("data/items.json"))!["goblin"]!["hp"]!);
        Assert.Equal("modded", assets.Load<string>("textures/goblin.png"));
        Assert.Equal("base-hero", assets.Load<string>("textures/hero.png"));
        vfs.Unmount(assets);
        Assert.Contains("\"hp\": 20", assets.Load<string>("data/items.json"));
    }

    [Fact]
    public void Scenes_And_Prefabs_Can_Be_Overridden()
    {
        var game = BaseGame();
        game.Add("prefabs/enemy.scene.json", Blitz.Net.Scene.PackedScene.Serialize(new Blitz.Net.Scene.Node2D("BaseEnemy")));
        var assets = new AssetManager().AddSource(game);
        Assert.Equal("BaseEnemy", assets.Load<Blitz.Net.Scene.PackedScene>("prefabs/enemy.scene.json").Instantiate().Name);
        var vfs = new ModFileSystem();
        vfs.SetLayers([Layer("prefab-mod", ("content/prefabs/enemy.scene.json", Blitz.Net.Scene.PackedScene.Serialize(new Blitz.Net.Scene.Node2D("ModdedEnemy"))))]);
        vfs.Mount(assets);
        Assert.Equal("ModdedEnemy", assets.Load<Blitz.Net.Scene.PackedScene>("prefabs/enemy.scene.json").Instantiate().Name);
    }

    [Fact]
    public void Content_Folders_Map_To_The_Root()
    {
        var src = TestUtil.Mod("multi", files: [("assets/a.txt", "A"), ("data/b.txt", "B"), ("readme.md", "R")]);
        var vfs = new ModFileSystem();
        vfs.SetLayers([new ModLayer("multi", src, ["assets", "data"])]);
        Assert.Equal("A", vfs.ReadAllText("a.txt"));
        Assert.Equal("B", vfs.ReadAllText("b.txt"));
        Assert.False(vfs.Exists("readme.md"));
        vfs.SetLayers([new ModLayer("multi", src, ["."])]);
        Assert.True(vfs.Exists("readme.md"));
        Assert.False(vfs.Exists("mod.json"));
    }

    [Theory]
    [InlineData("data/*.json", "data/items.json", true)]
    [InlineData("data/*.json", "data/sub/items.json", false)]
    [InlineData("data/**/*.json", "data/sub/items.json", true)]
    [InlineData("**/*.bvs.json", "a/b/c.bvs.json", true)]
    [InlineData("**/*.bvs.json", "c.bvs.json", true)]
    [InlineData("config/**", "config/x/y.json", true)]
    [InlineData("tex?.png", "tex1.png", true)]
    [InlineData("DATA/*.JSON", "data/items.json", true)]
    public void Globs(string pattern, string path, bool match) => Assert.Equal(match, ModPath.Glob(pattern, path));

    [Theory]
    [InlineData("../x")]
    [InlineData("a/../../x")]
    [InlineData("C:/Windows/x")]
    public void Paths_Cannot_Escape(string path) => Assert.Throws<UnauthorizedAccessException>(() => ModPath.Normalize(path));
}

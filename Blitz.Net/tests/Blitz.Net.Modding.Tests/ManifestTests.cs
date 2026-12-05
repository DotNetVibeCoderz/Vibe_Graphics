using Blitz.Net.Modding;

namespace Blitz.Net.Modding.Tests;

public class SemVerTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.2.0", "1.10.0", -1)]
    [InlineData("1.0.0-alpha", "1.0.0", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("2.0.0+build.5", "2.0.0+other", 0)]
    public void Compares_Per_Spec(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(SemVersion.Parse(a).CompareTo(SemVersion.Parse(b))));
        Assert.Equal(-sign, Math.Sign(SemVersion.Parse(b).CompareTo(SemVersion.Parse(a))));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("01.0.0")]
    [InlineData("1.0.0-")]
    [InlineData("v1.0.0")]
    [InlineData("1.0.0-01")]
    [InlineData("")]
    public void Rejects_Invalid(string text) => Assert.False(SemVersion.TryParse(text, out _));

    [Theory]
    [InlineData("^1.2.3", "1.2.3", true)]
    [InlineData("^1.2.3", "1.9.0", true)]
    [InlineData("^1.2.3", "2.0.0", false)]
    [InlineData("^1.2.3", "1.2.2", false)]
    [InlineData("^0.2.3", "0.2.9", true)]
    [InlineData("^0.2.3", "0.3.0", false)]
    [InlineData("~1.2.3", "1.2.9", true)]
    [InlineData("~1.2.3", "1.3.0", false)]
    [InlineData("1.x", "1.99.0", true)]
    [InlineData("1.2.*", "1.3.0", false)]
    [InlineData(">=1.0.0 <2.0.0", "1.5.0", true)]
    [InlineData(">=1.0.0 <2.0.0", "2.0.0", false)]
    [InlineData(">= 1.0.0", "1.0.0", true)]
    [InlineData("^1.0.0 || ^3.0.0", "3.1.0", true)]
    [InlineData("^1.0.0 || ^3.0.0", "2.1.0", false)]
    [InlineData("*", "9.9.9", true)]
    [InlineData("1.2.3", "1.2.3", true)]
    [InlineData("1.2.3", "1.2.4", false)]
    [InlineData("^1.0.0", "2.0.0-beta", false)]
    [InlineData("^1.0.0", "1.5.0-beta", false)]
    [InlineData(">=1.5.0-beta <2.0.0", "1.5.0-beta.2", true)]
    [InlineData("<=1.2", "1.2.7", true)]
    [InlineData("<1.2", "1.1.9", true)]
    [InlineData("<1.2", "1.2.0", false)]
    public void Ranges(string range, string version, bool expected) =>
        Assert.Equal(expected, VersionRange.Parse(range).Contains(SemVersion.Parse(version)));

    [Theory]
    [InlineData("^")]
    [InlineData(">=abc")]
    [InlineData("1.0.0 ||")]
    public void Invalid_Ranges(string range) => Assert.False(VersionRange.TryParse(range, out _, out _));
}

public class ManifestTests
{
    [Fact]
    public void Parses_Every_Field()
    {
        var json = """
        {
          "id": "goblin-rework", "name": "Goblin Rework", "version": "1.2.0-beta.1",
          "authors": ["Ana", "Budi"], "description": "Smarter goblins.",
          "game": "dungeon", "engine": ">=0.1.0 <1.0.0", "gameVersion": "^2.0.0",
          "dependencies": { "core-items": "^1.0.0", "music": { "version": "~2.1", "optional": true } },
          "loadAfter": ["hd-textures"], "loadBefore": ["ui-skin"],
          "permissions": ["audio", "scene.spawn"],
          "entryPoints": { "scripts": ["scripts/goblin.bvs.json"], "plugin": "plugins/Goblin.dll" },
          "content": ["content", "extra"], "tags": ["ai"], "homepage": "https://example.com",
        }
        """;
        var diags = new List<ModDiagnostic>();
        var m = ModManifest.Parse(json, diags);
        Assert.NotNull(m);
        Assert.Empty(diags);
        Assert.Equal("goblin-rework", m.Id);
        Assert.Equal(SemVersion.Parse("1.2.0-beta.1"), m.Version);
        Assert.Equal(["Ana", "Budi"], m.Authors);
        Assert.Equal(2, m.Dependencies.Count);
        Assert.True(m.Dependencies[1].Optional);
        Assert.True(m.Dependencies[1].Range.Contains(SemVersion.Parse("2.1.5")));
        Assert.Equal(["hd-textures"], m.LoadAfter);
        Assert.Equal("plugins/Goblin.dll", m.EntryPoints.Plugin);
        Assert.Equal(["content", "extra"], m.Content);

        // round trip
        var again = ModManifest.Parse(m.ToJson());
        Assert.Equal(m.Id, again.Id);
        Assert.Equal(m.Version, again.Version);
        Assert.Equal(m.Dependencies.Select(d => d.ToString()), again.Dependencies.Select(d => d.ToString()));
        Assert.Equal(m.Permissions, again.Permissions);
        Assert.Equal(m.EntryPoints.Scripts, again.EntryPoints.Scripts);
        Assert.Equal(m.Engine.Text, again.Engine.Text);
    }

    [Fact]
    public void Dependencies_As_Array()
    {
        var m = TestUtil.Parse("aa", extra: """ "dependencies": [ { "id": "bb", "version": "^2.0.0" }, { "id": "cc", "optional": true } ] """);
        Assert.Equal("bb", m.Dependencies[0].Id);
        Assert.True(m.Dependencies[1].Optional);
        Assert.Equal("*", m.Dependencies[1].Range.Text);
    }

    [Theory]
    [InlineData("""{ "name": "x", "version": "1.0.0" }""", ModCodes.MissingField)]
    [InlineData("""{ "id": "Bad Id", "name": "x", "version": "1.0.0" }""", ModCodes.InvalidId)]
    [InlineData("""{ "id": "ok", "name": "x", "version": "1.0" }""", ModCodes.InvalidVersion)]
    [InlineData("""{ "id": "ok", "name": "x", "version": "1.0.0", "engine": ">=banana" }""", ModCodes.InvalidRange)]
    [InlineData("""{ "id": "ok", "name": "x", "version": "1.0.0", "dependencies": { "dep": "^^1" } }""", ModCodes.InvalidRange)]
    [InlineData("""{ "id": "ok", "name": "x", "version": "1.0.0", "authors": "a", "tags": 5 }""", ModCodes.WrongType)]
    [InlineData("""{ "id": "ok", "name": "x", "version": "1.0.0", "entryPoints": { "scripts": ["../evil.bvs.json"] } }""", ModCodes.InvalidPath)]
    [InlineData("""{ "id": "ok", "name": "x", "version": "1.0.0", "content": ["C:/Windows"] }""", ModCodes.InvalidPath)]
    [InlineData("""{ "id": "ok", "name": "x", "version": "1.0.0", "dependencies": { "ok": "*" } }""", ModCodes.SelfDependency)]
    [InlineData("""not json""", ModCodes.ManifestUnreadable)]
    [InlineData("""[1,2]""", ModCodes.ManifestUnreadable)]
    public void Reports_Schema_Errors(string json, string code)
    {
        var diags = new List<ModDiagnostic>();
        var m = ModManifest.Parse(json, diags);
        Assert.Null(m);
        Assert.Contains(diags, d => d.IsError && d.Code == code);
    }

    [Fact]
    public void Unknown_Fields_And_Permissions_Are_Warnings()
    {
        var diags = new List<ModDiagnostic>();
        var m = ModManifest.Parse(TestUtil.Manifest("ok", extra: """ "dependecies": {}, "permissions": ["teleport"] """), diags);
        Assert.NotNull(m);
        Assert.Contains(diags, d => d.Code == ModCodes.UnknownField && d.Severity == ModSeverity.Warning && d.Message.Contains("dependecies"));
        Assert.Contains(diags, d => d.Code == ModCodes.UnknownPermission && d.Severity == ModSeverity.Warning);
    }

    [Theory]
    [InlineData("ab", true)]
    [InlineData("my-mod_2.x", true)]
    [InlineData("a", false)]
    [InlineData("-mod", false)]
    [InlineData("Mod", false)]
    [InlineData("mod with space", false)]
    public void Id_Rules(string id, bool valid) => Assert.Equal(valid, ModManifest.IsValidId(id));
}

public class ResolverTests
{
    private static readonly ModEnvironment Env = new() { GameId = "dungeon", EngineVersion = new SemVersion(0, 4, 0) };

    private static string Ids(ModResolution r) => string.Join(",", r.LoadOrder.Select(m => m.Id));

    [Fact]
    public void Dependencies_Load_First()
    {
        var mods = new[]
        {
            TestUtil.Parse("zz-ui", extra: """ "dependencies": { "core": "^1.0.0" } """),
            TestUtil.Parse("core", "1.4.0"),
            TestUtil.Parse("addon", extra: """ "dependencies": { "zz-ui": "*", "core": ">=1.2.0" } """),
            TestUtil.Parse("aaa-standalone"),
        };
        var r = ModResolver.Resolve(mods, Env);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        Assert.Equal("aaa-standalone,core,zz-ui,addon", Ids(r));
    }

    [Fact]
    public void Preferred_Order_Breaks_Ties_Only()
    {
        var mods = new[] { TestUtil.Parse("aa"), TestUtil.Parse("bb"), TestUtil.Parse("cc", extra: """ "dependencies": { "aa": "*" } """) };
        var r = ModResolver.Resolve(mods, Env, ["cc", "bb", "aa"]);
        Assert.Equal("bb,aa,cc", Ids(r)); // cc wants to be first but needs aa
    }

    [Fact]
    public void Load_Hints_Apply_And_Contradictions_Are_Ignored()
    {
        var mods = new[]
        {
            TestUtil.Parse("textures", extra: """ "loadAfter": ["base-art", "not-installed"] """),
            TestUtil.Parse("base-art"),
            TestUtil.Parse("ui", extra: """ "loadBefore": ["base-art"] """),
            TestUtil.Parse("lib"),
            TestUtil.Parse("user", extra: """ "dependencies": { "lib": "*" }, "loadBefore": ["lib"] """),
        };
        var r = ModResolver.Resolve(mods, Env);
        Assert.True(r.Success);
        var order = r.LoadOrder.Select(m => m.Id).ToList();
        Assert.True(order.IndexOf("base-art") < order.IndexOf("textures"));
        Assert.True(order.IndexOf("ui") < order.IndexOf("base-art"));
        Assert.True(order.IndexOf("lib") < order.IndexOf("user"));
        Assert.Contains(r.Diagnostics, d => d.Code == ModCodes.HintIgnored && d.ModId == "user");
    }

    [Fact]
    public void Cycles_Are_Detected_And_Dependents_Fail()
    {
        var mods = new[]
        {
            TestUtil.Parse("aa", extra: """ "dependencies": { "bb": "*" } """),
            TestUtil.Parse("bb", extra: """ "dependencies": { "cc": "*" } """),
            TestUtil.Parse("cc", extra: """ "dependencies": { "aa": "*" } """),
            TestUtil.Parse("dd", extra: """ "dependencies": { "aa": "*" } """),
            TestUtil.Parse("ee"),
        };
        var r = ModResolver.Resolve(mods, Env);
        Assert.Equal("ee", Ids(r));
        var cycle = r.Diagnostics.First(d => d.Code == ModCodes.DependencyCycle);
        Assert.Contains("aa -> bb -> cc -> aa", cycle.Message);
        Assert.Contains(r.Diagnostics, d => d.Code == ModCodes.DependencyFailed && d.ModId == "dd");
        Assert.Equal(["aa", "bb", "cc", "dd"], r.Failed.Order());
    }

    [Fact]
    public void Missing_And_Incompatible_Dependencies()
    {
        var mods = new[]
        {
            TestUtil.Parse("needs-missing", extra: """ "dependencies": { "ghost": "^1.0.0" } """),
            TestUtil.Parse("old-lib", "1.0.0"),
            TestUtil.Parse("needs-new", extra: """ "dependencies": { "old-lib": "^2.0.0" } """),
            TestUtil.Parse("optional-ok", extra: """ "dependencies": { "ghost": { "version": "*", "optional": true } } """),
            TestUtil.Parse("chain", extra: """ "dependencies": { "needs-new": "*" } """),
        };
        var r = ModResolver.Resolve(mods, Env);
        Assert.Contains(r.Diagnostics, d => d.Code == ModCodes.MissingDependency && d.ModId == "needs-missing" && d.Message.Contains("ghost"));
        Assert.Contains(r.Diagnostics, d => d.Code == ModCodes.IncompatibleDependency && d.ModId == "needs-new" && d.Message.Contains("1.0.0"));
        Assert.Contains(r.Diagnostics, d => d.Code == ModCodes.DependencyFailed && d.ModId == "chain");
        Assert.Equal("old-lib,optional-ok", Ids(r));
    }

    [Fact]
    public void Duplicate_Ids_Keep_The_Highest_Version()
    {
        var r = ModResolver.Resolve([TestUtil.Parse("dup", "1.0.0"), TestUtil.Parse("dup", "1.3.0"), TestUtil.Parse("other")], Env);
        var d = Assert.Single(r.Diagnostics, d => d.Code == ModCodes.DuplicateId);
        Assert.True(d.IsError);
        Assert.Equal(SemVersion.Parse("1.3.0"), r.LoadOrder.Single(m => m.Id == "dup").Version);
    }

    [Fact]
    public void Game_And_Engine_Compatibility()
    {
        var r = ModResolver.Resolve([
            TestUtil.Parse("other-game", extra: """ "game": "racer" """),
            TestUtil.Parse("future", extra: """ "engine": ">=1.0.0" """),
            TestUtil.Parse("fits", extra: """ "game": "dungeon", "engine": "^0.4.0" """),
        ], Env);
        Assert.Contains(r.Diagnostics, d => d.Code == ModCodes.WrongGame && d.ModId == "other-game");
        Assert.Contains(r.Diagnostics, d => d.Code == ModCodes.EngineIncompatible && d.ModId == "future");
        Assert.Equal("fits", Ids(r));
    }

    [Fact]
    public void Deterministic()
    {
        var mods = Enumerable.Range(0, 30).Select(i => TestUtil.Parse($"m{i:00}", extra: i > 0 ? $$""" "dependencies": { "m{{i / 3:00}}": "*" } """ : "")).ToArray();
        var a = Ids(ModResolver.Resolve(mods, Env));
        var b = Ids(ModResolver.Resolve(mods.Reverse(), Env));
        Assert.Equal(a, b);
    }
}

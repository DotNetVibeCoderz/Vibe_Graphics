using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Blitz.Net.Assets;
using Blitz.Net.ModIo;
using Blitz.Net.Modding;
using Blitz.Net.Scene;
using Blitz.Net.Steam;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding.Tests;

/// <summary>A tiny mod.io server: subscriptions, file downloads and uploads.</summary>
internal sealed class FakeModIo : HttpMessageHandler
{
    public readonly List<(long Id, string Name, long FileId, byte[] Zip, string Version)> Subscribed = [];
    public readonly List<string> Requests = [];
    public byte[]? LastUpload;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.Add(request.Method + " " + path);
        if (request.Method == HttpMethod.Get && path.EndsWith("/me/subscribed"))
        {
            var data = string.Join(",", Subscribed.Select(s => $$"""
                { "id": {{s.Id}}, "game_id": 7, "name": "{{s.Name}}", "name_id": "{{s.Name}}", "summary": "",
                  "modfile": { "id": {{s.FileId}}, "mod_id": {{s.Id}}, "filesize": {{s.Zip.Length}}, "filename": "m.zip", "version": "{{s.Version}}",
                               "virus_positive": 0, "filehash": { "md5": "{{Convert.ToHexStringLower(MD5.HashData(s.Zip))}}" },
                               "download": { "binary_url": "https://download.test/files/{{s.FileId}}.zip", "date_expires": 0 } } }
                """));
            return Json($$"""{ "data": [{{data}}], "result_count": {{Subscribed.Count}}, "result_offset": 0, "result_limit": 100, "result_total": {{Subscribed.Count}} }""");
        }
        if (request.Method == HttpMethod.Get && path.StartsWith("/files/"))
        {
            var id = long.Parse(Path.GetFileNameWithoutExtension(path));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Subscribed.First(s => s.FileId == id).Zip) };
        }
        if (request.Method == HttpMethod.Post && path.EndsWith("/files"))
        {
            LastUpload = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            return Json("""{ "id": 9001, "mod_id": 55, "filename": "up.zip", "version": "1.0.0" }""");
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"code":404,"error_ref":0,"message":"nf"}}""") };
    }

    private static HttpResponseMessage Json(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
}

public class ManagerTests
{
    private static byte[] Zip(MemoryModSource src) => ModPackager.Pack(src, null, []);

    [Fact]
    public async Task Discovers_From_Folders_Steam_Workshop_And_ModIo()
    {
        var root = TestUtil.TempDir("providers");
        // local: one unpacked folder and one package
        var local = Path.Combine(root, "local");
        TestUtil.WriteFolder(Path.Combine(local, "folder-mod"), TestUtil.Mod("folder-mod"));
        File.WriteAllBytes(Path.Combine(local, "packed.blitzmod"), Zip(TestUtil.Mod("packed-mod")));
        File.WriteAllText(Path.Combine(local, "garbage.blitzmod"), "not a zip");
        // workshop: two installed items (folder, package), one not installed
        var ws1 = Path.Combine(root, "workshop", "1001");
        TestUtil.WriteFolder(ws1, TestUtil.Mod("workshop-a"));
        var ws2 = Path.Combine(root, "workshop", "1002");
        Directory.CreateDirectory(ws2);
        File.WriteAllBytes(Path.Combine(ws2, "b.blitzmod"), Zip(TestUtil.Mod("workshop-b", "2.0.0")));
        using var steam = new FakeSteamPlatform(appId: 480);
        steam.SubscribedItems.Add(new WorkshopItem(1001, WorkshopItemState.Subscribed | WorkshopItemState.Installed, new WorkshopInstallInfo(10, ws1, DateTimeOffset.UtcNow)));
        steam.SubscribedItems.Add(new WorkshopItem(1002, WorkshopItemState.Subscribed | WorkshopItemState.Installed | WorkshopItemState.NeedsUpdate, new WorkshopInstallInfo(10, ws2, DateTimeOffset.UtcNow)));
        steam.SubscribedItems.Add(new WorkshopItem(1003, WorkshopItemState.Subscribed | WorkshopItemState.Downloading, null));
        // mod.io: one subscription
        var fake = new FakeModIo();
        fake.Subscribed.Add((77, "io-mod", 500, Zip(TestUtil.Mod("io-mod", "1.0.0")), "1.0.0"));
        using var client = new ModIoClient(new ModIoOptions { GameId = 7, ApiKey = "k", AccessToken = "t" }, new HttpClient(fake));
        var cache = Path.Combine(root, "modio-cache");

        var m = new ModManager().AddFolder(local).AddSteamWorkshop(steam).AddModIo(client, cache);
        await m.DiscoverAsync();
        Assert.Equal(["folder-mod", "packed-mod", "workshop-a", "workshop-b", "io-mod"], m.Mods.Select(x => x.Id));
        Assert.Equal(ModOrigin.SteamWorkshop, m.Get("workshop-b")!.Origin);
        Assert.Equal(1002UL, m.Get("workshop-b")!.Candidate.WorkshopId);
        Assert.True(m.Get("workshop-b")!.Candidate.UpdateAvailable);
        Assert.Equal(77L, m.Get("io-mod")!.Candidate.ModIoId);
        Assert.Contains(m.Diagnostics, d => d.Code == ModCodes.SourceFailed && d.Message.Contains("garbage"));
        Assert.True(File.Exists(Path.Combine(cache, "77", "500", "mod.json")));

        m.Apply();
        Assert.All(m.Mods, x => Assert.Equal(ModState.Active, x.State));

        // a new file on mod.io: an update; without auto update the cached copy keeps loading
        fake.Subscribed[0] = (77, "io-mod", 501, Zip(TestUtil.Mod("io-mod", "1.1.0")), "1.1.0");
        var provider = new ModIoModProvider(client, cache) { AutoUpdate = false };
        var updates = await provider.CheckForUpdatesAsync();
        Assert.Equal(500L, Assert.Single(updates).InstalledFileId);
        var diags = new List<ModDiagnostic>();
        var found = await provider.DiscoverAsync(diags);
        Assert.True(found[0].UpdateAvailable);
        Assert.Equal("1.0.0", found[0].Manifest.Version.ToString());
        Assert.Contains(diags, d => d.Code == ModCodes.UpdateAvailable);
        // with auto update it downloads 501 and drops 500
        await m.DiscoverAsync();
        Assert.Equal("1.1.0", m.Get("io-mod")!.Manifest.Version.ToString());
        Assert.False(Directory.Exists(Path.Combine(cache, "77", "500")));
    }

    [Fact]
    public void Enable_Disable_And_Load_Order_Persist()
    {
        var store = new MemoryModSettingsStore();
        ModManager Make()
        {
            var mm = new ModManager { SettingsStore = store };
            mm.AddSource(TestUtil.Mod("aa")).AddSource(TestUtil.Mod("bb")).AddSource(TestUtil.Mod("cc"));
            mm.Discover();
            return mm;
        }
        var m = Make();
        Assert.Equal(["aa", "bb", "cc"], m.Mods.Select(x => x.Id));
        m.SetEnabled("bb", false);
        m.Move("cc", 0);
        m.Apply();
        Assert.Equal(["cc", "aa"], m.LoadOrder.Select(x => x.Id));
        Assert.Equal(ModState.Disabled, m.Get("bb")!.State);

        var again = Make();
        Assert.Equal(["cc", "aa", "bb"], again.Mods.Select(x => x.Id));
        Assert.False(again.IsEnabled("bb"));
        again.Apply();
        Assert.Equal(["cc", "aa"], again.LoadOrder.Select(x => x.Id));
        Assert.True(store.SaveCount >= 2);
        Assert.Contains("\"enabled\": false", store.Json);
    }

    [Fact]
    public void Apply_Mounts_Content_And_Reports_Conflicts()
    {
        var game = new MemorySource();
        game.Add("data/items.json", """{ "goblin": { "hp": 20 } }""");
        var assets = new AssetManager().AddSource(game);
        var m = new ModManager();
        m.AddSource(TestUtil.Mod("skin-a", files: ("content/textures/hero.png", "A")))
         .AddSource(TestUtil.Mod("skin-b", files: ("content/textures/hero.png", "B")))
         .AddSource(TestUtil.Mod("buff", files: ("content/data/items.patch.json", """{ "goblin": { "hp": 40 } }""")));
        m.Attach(null, assets);
        m.Discover(); m.Apply();
        Assert.Equal("B", assets.Load<string>("textures/hero.png"));
        Assert.Equal(40, (int)JsonNode.Parse(assets.Load<string>("data/items.json"))!["goblin"]!["hp"]!);
        var c = Assert.Single(m.Conflicts);
        Assert.Equal(["skin-a", "skin-b"], c.Mods);
        Assert.Contains("conflict: textures/hero.png", m.Report());

        m.SetOrder(["skin-b", "skin-a", "buff"]);
        m.Apply();
        Assert.Equal("A", assets.Load<string>("textures/hero.png"));

        m.SetEnabled("buff", false);
        m.Apply();
        Assert.Equal(20, (int)JsonNode.Parse(assets.Load<string>("data/items.json"))!["goblin"]!["hp"]!);
    }

    [Fact]
    public void A_Faulted_Mod_Loses_Its_Content_And_Its_Dependents()
    {
        var b = new VsBuilder("Hang");
        var u = b.Node("event.update", 0, 0);
        var w = b.Node("flow.while", 200, 0, "max", "100000000");
        b.Lit(w, "cond", "true").Exec(u, w);
        var bad = SandboxTests.ScriptMod("bad", [], b.Document).Add("content/textures/boss.png", "evil");
        var dependent = TestUtil.Mod("addon", extra: """ "dependencies": { "bad": "*" } """, files: ("content/textures/addon.png", "x"));
        var assets = new AssetManager().AddSource(new MemorySource());
        var tree = new SceneTree();
        var m = new ModManager();
        m.AddSource(bad).AddSource(dependent).Attach(tree, assets);
        m.Discover(); m.Apply();
        Assert.True(assets.Exists("textures/boss.png"));
        SandboxTests.Step(tree, m, 2);
        Assert.Equal(ModState.Faulted, m.Get("bad")!.State);
        Assert.Equal(ModState.Faulted, m.Get("addon")!.State);
        Assert.Contains(m.Get("addon")!.Diagnostics, d => d.Code == ModCodes.DependencyFailed);
        Assert.False(assets.Exists("textures/boss.png"));
        Assert.False(assets.Exists("textures/addon.png"));
        Assert.False(m.IsEnabled("bad"));   // switched off until the player enables it again
        Assert.Equal(ModCodes.BudgetExceeded, m.Get("bad")!.LastFault!.Code);
        m.Apply();
        Assert.Equal(ModState.Disabled, m.Get("bad")!.State);
        Assert.NotNull(m.Get("bad")!.LastFault);
        Assert.Equal(ModState.Failed, m.Get("addon")!.State);   // its dependency is off now
        m.SetEnabled("bad", true);
        Assert.Null(m.Get("bad")!.LastFault);
    }

    [Fact]
    public void Hot_Reload_Picks_Up_Content_And_Script_Changes()
    {
        var game = new MemorySource();
        game.Add("data/items.json", """{ "goblin": { "hp": 20 } }""");
        var assets = new AssetManager().AddSource(game);
        var tree = new SceneTree();
        var printer = new VsBuilder("P");
        printer.Exec(printer.Node("event.ready", 0, 0), printer.Node("debug.print", 200, 0));
        var src = SandboxTests.ScriptMod("live", [], printer.Document).Add("content/data/items.patch.json", """{ "goblin": { "hp": 30 } }""");
        var m = new ModManager { HotReload = true, HotReloadInterval = 0.1f };
        m.AddSource(src).Attach(tree, assets);
        m.Discover(); m.Apply();
        var reloaded = new List<string>();
        m.Reloaded += (mod, files) => reloaded.AddRange(files);
        Assert.Equal(30, (int)JsonNode.Parse(assets.Load<string>("data/items.json"))!["goblin"]!["hp"]!);
        var firstSandbox = m.Get("live")!.Sandbox;

        src.Add("content/data/items.patch.json", """{ "goblin": { "hp": 31 } }""");
        SandboxTests.Step(tree, m, 10);
        Assert.Equal(["content/data/items.patch.json"], reloaded);
        Assert.Equal(31, (int)JsonNode.Parse(assets.Load<string>("data/items.json"))!["goblin"]!["hp"]!);
        Assert.Same(firstSandbox, m.Get("live")!.Sandbox);

        printer.Document.Name = "P2";
        src.Add("scripts/s0.bvs.json", VsRuntime.Serialize(printer.Document));
        SandboxTests.Step(tree, m, 10);
        Assert.NotSame(firstSandbox, m.Get("live")!.Sandbox);
        Assert.Equal("P2", m.Get("live")!.Sandbox!.Scripts[0].Document!.Name);

        // a broken edit fails the mod; fixing it brings it back
        src.Add("scripts/s0.bvs.json", "{ broken");
        SandboxTests.Step(tree, m, 10);
        Assert.Equal(ModState.Failed, m.Get("live")!.State);
        src.Add("scripts/s0.bvs.json", VsRuntime.Serialize(printer.Document));
        SandboxTests.Step(tree, m, 10);
        Assert.Equal(ModState.Active, m.Get("live")!.State);
    }

    [Fact]
    public void Hot_Reload_Watches_Folders()
    {
        var parent = TestUtil.TempDir("hot");
        var dir = Path.Combine(parent, "disk");
        TestUtil.WriteFolder(dir, TestUtil.Mod("disk", files: ("content/a.txt", "one")));
        var assets = new AssetManager().AddSource(new MemorySource());
        var m = new ModManager();
        m.AddFolder(parent).Attach(null, assets);
        m.Discover();
        m.Apply();
        Assert.Equal("one", assets.Load<string>("a.txt"));
        File.WriteAllText(Path.Combine(dir, "content", "a.txt"), "two");
        File.SetLastWriteTimeUtc(Path.Combine(dir, "content", "a.txt"), DateTime.UtcNow.AddSeconds(5));
        Assert.Equal(1, m.CheckForChanges());
        Assert.Equal("two", assets.Load<string>("a.txt"));
    }

    [Fact]
    public async Task Publishes_To_Workshop_And_ModIo()
    {
        var dir = TestUtil.TempDir("publish");
        TestUtil.WriteFolder(dir, TestUtil.Mod("publish-me", "1.2.3", extra: """ "description": "A test mod." """, files: ("content/a.txt", "A")));
        using var steam = new FakeSteamPlatform();
        using var key = ModSigningKey.Create();
        var task = ModPublisher.PublishToWorkshopAsync(steam, dir, new WorkshopPublishOptions { SigningKey = key });
        for (int i = 0; i < 20 && !task.IsCompleted; i++) steam.RunCallbacks();
        var r = await task;
        Assert.True(r.Success, r.Message);
        var draft = steam.PublishedItems[r.WorkshopItemId];
        Assert.Equal("publish-me", draft.Title);
        Assert.Equal("A test mod.", draft.Description);
        Assert.Contains("1.2.3", draft.ChangeNote);

        var fake = new FakeModIo();
        using var client = new ModIoClient(new ModIoOptions { GameId = 7, ApiKey = "k", AccessToken = "t" }, new HttpClient(fake));
        var io = await ModPublisher.PublishToModIoAsync(client, 55, dir, "first", key);
        Assert.True(io.Success, io.Message);
        Assert.Equal(9001, io.ModIoFile!.Id);
        Assert.Contains("POST /v1/games/7/mods/55/files", fake.Requests);
        Assert.Contains("1.2.3", Encoding.UTF8.GetString(fake.LastUpload!));

        File.WriteAllText(Path.Combine(dir, "mod.json"), "{ }");
        var bad = await ModPublisher.PublishToModIoAsync(client, 55, dir);
        Assert.False(bad.Success);
        Assert.Contains(bad.Diagnostics, d => d.Code == ModCodes.MissingField);
    }
}

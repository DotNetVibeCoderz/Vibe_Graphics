using System.Runtime.InteropServices;
using System.Text;
using Blitz.Net.Networking;
using Blitz.Net.Steam;
using Blitz.Net.Steam.Native;

namespace Blitz.Net.Steam.Tests;

public class SteamPlatformTests
{
    [Fact]
    public async Task TryInit_Without_Steam_Returns_Offline_Fallback()
    {
        using var steam = SteamPlatform.TryInit(480);
        if (steam.IsAvailable) return; // a developer machine with Steam + the SDK DLL: nothing to assert here
        Assert.Contains(steam.InitResult, new[] { SteamInitResult.LibraryNotFound, SteamInitResult.NoSteamClient, SteamInitResult.Failed, SteamInitResult.IncompatibleLibrary });
        Assert.False(string.IsNullOrEmpty(steam.StatusMessage));
        // everything is a harmless no-op
        steam.RunCallbacks();
        Assert.Equal(0UL, steam.User.SteamId);
        Assert.False(steam.Stats.UnlockAchievement("ACH_WIN_ONE_GAME"));
        Assert.False(steam.Stats.StoreStats());
        Assert.Empty(steam.Workshop.GetSubscribedItems());
        Assert.False((await steam.Workshop.SubmitItemAsync(new WorkshopItemDraft { Title = "x" })).Success);
        Assert.False(steam.P2P.SendTo(1, [1, 2, 3], SteamSendFlags.Reliable, 0));
        using var t = new SteamRelayTransport(steam.P2P);
        t.Send(SteamRelayTransport.AddressOf(76561197960265729UL), [1]);
        Assert.Equal(1, t.SendFailures);
        Assert.False(t.TryReceive(new byte[16], out _, out _));
    }

    [Fact]
    public void Library_File_Name_Matches_Platform()
    {
        string name = SteamPlatform.RequiredLibraryFileName;
        if (OperatingSystem.IsWindows()) Assert.Equal("steam_api64.dll", name);
        else if (OperatingSystem.IsMacOS()) Assert.Equal("libsteam_api.dylib", name);
        else Assert.Equal("libsteam_api.so", name);
    }

    [Fact]
    public void Native_Struct_Layouts_Match_The_Headers()
    {
        // CallbackMsg_t padded to the pack(8) size; SteamNetworkingIdentity is pack(1), 136 bytes.
        Assert.Equal(24, Marshal.SizeOf<CallbackMsg>());
        Assert.Equal(8, (int)Marshal.OffsetOf<CallbackMsg>(nameof(CallbackMsg.Param)));
        Assert.Equal(16, (int)Marshal.OffsetOf<CallbackMsg>(nameof(CallbackMsg.ParamSize)));
        Assert.Equal(136, Marshal.SizeOf<SteamNetworkingIdentity>());
        Assert.Equal(8, (int)Marshal.OffsetOf<SteamNetworkingIdentity>(nameof(SteamNetworkingIdentity.SteamId64)));
        var id = SteamNetworkingIdentity.FromSteamId(76561197960265728UL);
        Assert.Equal(16, id.Type);
        Assert.Equal(8, id.Size);
        // SteamNetworkingMessage_t: identity follows pData(8) + cbSize(4) + conn(4); then 3 int64 + 2 fn pointers, then channel
        Assert.Equal(16, SteamCallbacks.MsgIdentity);
        Assert.Equal(16 + 136 + 8 * 3 + 8 * 2, SteamCallbacks.MsgChannel);
        Assert.Equal(703, SteamCallbacks.ApiCallCompleted);
        Assert.Equal(3403, SteamCallbacks.CreateItemResult);
        Assert.Equal(3404, SteamCallbacks.SubmitItemUpdateResult);
        Assert.Equal(1251, SteamCallbacks.SessionRequest);
        Assert.Equal(OperatingSystem.IsWindows() ? 8 : 4, SteamCallbacks.CreateItemIdOffset);
    }
}

public class FakeSteamTests
{
    [Fact]
    public void Stats_And_Achievements()
    {
        using var steam = new FakeSteamPlatform();
        steam.IntStats["NumGames"] = 3;
        steam.FloatStats["FeetTraveled"] = 1.5f;
        steam.Achievements["ACH_WIN_ONE_GAME"] = false;
        steam.Achievements["ACH_TRAVEL_FAR"] = false;

        Assert.True(steam.Stats.TryGetStat("NumGames", out int games));
        Assert.Equal(3, games);
        Assert.True(steam.Stats.SetStat("NumGames", games + 1));
        Assert.True(steam.Stats.SetStat("FeetTraveled", 99.5f));
        Assert.False(steam.Stats.SetStat("Unknown", 1));
        Assert.True(steam.Stats.UnlockAchievement("ACH_WIN_ONE_GAME"));
        Assert.False(steam.Stats.UnlockAchievement("ACH_NOT_DEFINED"));
        Assert.True(steam.Stats.IndicateProgress("ACH_TRAVEL_FAR", 40, 100));
        Assert.False(steam.Stats.IndicateProgress("ACH_TRAVEL_FAR", 140, 100));
        Assert.True(steam.Stats.StoreStats());

        Assert.True(steam.Stats.TryGetAchievement("ACH_WIN_ONE_GAME", out bool won) && won);
        Assert.Equal(4, steam.IntStats["NumGames"]);
        Assert.Equal(("ACH_TRAVEL_FAR", 40u, 100u), Assert.Single(steam.ProgressToasts));
        Assert.Equal(1, steam.StoreCount);
        Assert.True(steam.Stats.ClearAchievement("ACH_WIN_ONE_GAME"));
        Assert.False(steam.Achievements["ACH_WIN_ONE_GAME"]);
    }

    [Fact]
    public async Task Workshop_Create_And_Submit_Reports_Progress()
    {
        using var steam = new FakeSteamPlatform();
        var dir = Directory.CreateTempSubdirectory("blitz-ugc");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "level.json"), "{}");
            var progress = new List<WorkshopUploadProgress>();
            var task = steam.Workshop.SubmitItemAsync(new WorkshopItemDraft
            {
                Title = "Canyon run", Description = "A fast level", ContentFolder = dir.FullName, ChangeNote = "first", Visibility = WorkshopVisibility.Public,
            }, new SyncProgress<WorkshopUploadProgress>(progress.Add));
            Assert.False(task.IsCompleted); // async like Steam: completes during RunCallbacks
            for (int i = 0; i < 20 && !task.IsCompleted; i++) steam.RunCallbacks();
            var result = await task;
            Assert.True(result.Success);
            Assert.NotEqual(0UL, result.ItemId);
            Assert.Equal("Canyon run", steam.PublishedItems[result.ItemId].Title);
            Assert.Contains(progress, p => p.Status == WorkshopUpdateStatus.UploadingContent);
            Assert.Equal(WorkshopUpdateStatus.CommittingChanges, progress[^1].Status);
            Assert.Equal(1.0, progress[^1].Fraction);

            // update the same item
            var again = steam.Workshop.SubmitItemAsync(new WorkshopItemDraft { ItemId = result.ItemId, Title = "Canyon run v2" });
            for (int i = 0; i < 20 && !again.IsCompleted; i++) steam.RunCallbacks();
            Assert.Equal(result.ItemId, (await again).ItemId);
            Assert.Equal("Canyon run v2", steam.PublishedItems[result.ItemId].Title);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Workshop_Missing_Folder_And_Failure()
    {
        using var steam = new FakeSteamPlatform();
        var missing = steam.Workshop.SubmitItemAsync(new WorkshopItemDraft { Title = "x", ContentFolder = Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid()) });
        steam.RunCallbacks();
        Assert.Equal(SteamResult.FileNotFound, (await missing).Result);
        steam.FailNextSubmit = true;
        var failing = steam.Workshop.SubmitItemAsync(new WorkshopItemDraft { Title = "y" });
        for (int i = 0; i < 20 && !failing.IsCompleted; i++) steam.RunCallbacks();
        Assert.False((await failing).Success);
    }

    [Fact]
    public void Workshop_Subscribed_Items_And_Install_Info()
    {
        using var steam = new FakeSteamPlatform();
        steam.SubscribedItems.Add(new WorkshopItem(11, WorkshopItemState.Subscribed | WorkshopItemState.Installed,
            new WorkshopInstallInfo(1234, "C:/steam/workshop/content/480/11", DateTimeOffset.FromUnixTimeSeconds(1_700_000_000))));
        steam.SubscribedItems.Add(new WorkshopItem(12, WorkshopItemState.Subscribed | WorkshopItemState.Downloading, null));
        var items = steam.Workshop.GetSubscribedItems();
        Assert.Equal(2, items.Count);
        Assert.True(items[0].IsInstalled);
        Assert.True(steam.Workshop.TryGetInstallInfo(11, out var info));
        Assert.Equal(1234UL, info.SizeOnDisk);
        Assert.False(steam.Workshop.TryGetInstallInfo(12, out _));
        Assert.Equal(WorkshopItemState.Subscribed | WorkshopItemState.Downloading, steam.Workshop.GetItemState(12));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

public class SteamRelayTransportTests
{
    private const ulong Alice = 76561197960265730UL, Bob = 76561197960265731UL;

    [Fact]
    public void Unknown_Senders_Need_Acceptance()
    {
        var net = new FakeSteamNetwork();
        using var a = new FakeSteamPlatform(steamId: Alice, network: net);
        using var b = new FakeSteamPlatform(steamId: Bob, network: net);
        using var ta = new SteamRelayTransport(a.P2P);
        using var tb = new SteamRelayTransport(b.P2P);
        var buf = new byte[64];

        ta.Send(SteamRelayTransport.AddressOf(Bob), "hi"u8);
        b.RunCallbacks();
        Assert.False(tb.TryReceive(buf, out _, out _)); // Bob never talked to Alice and did not allow her

        tb.Allow(Alice);
        ta.Send(SteamRelayTransport.AddressOf(Bob), "hi again"u8);
        b.RunCallbacks(); // the session request is posted again and now accepted
        Assert.True(tb.TryReceive(buf, out int n, out var from));
        Assert.Equal(Alice, SteamRelayTransport.SteamIdOf(from));
        Assert.Equal("hi", Encoding.UTF8.GetString(buf, 0, n));
    }

    [Fact]
    public void Accept_Anyone_Accepts_On_Session_Request()
    {
        var net = new FakeSteamNetwork();
        using var a = new FakeSteamPlatform(steamId: Alice, network: net);
        using var b = new FakeSteamPlatform(steamId: Bob, network: net);
        using var ta = new SteamRelayTransport(a.P2P);
        using var tb = new SteamRelayTransport(b.P2P) { AcceptAnyone = true };
        ta.Send(SteamRelayTransport.AddressOf(Bob), "yo"u8);
        b.RunCallbacks();
        Assert.True(tb.TryReceive(new byte[16], out int n, out _));
        Assert.Equal(2, n);
        Assert.Equal(SteamRelayTransport.AddressOf(Alice), ta.LocalAddress);
    }

    [Fact]
    public void Client_Server_Runs_Over_Steam_Relay()
    {
        var net = new FakeSteamNetwork { LossRate = 0.1f };
        using var a = new FakeSteamPlatform(steamId: Alice, network: net);
        using var b = new FakeSteamPlatform(steamId: Bob, network: net);
        var server = new NetServer(new SteamRelayTransport(a.P2P) { AcceptAnyone = true });
        var client = new NetClient(new SteamRelayTransport(b.P2P));
        var got = new List<string>();
        server.MessageReceived += (_, m, _) => got.Add(Encoding.UTF8.GetString(m));
        double t = 0;
        client.Connect(SteamRelayTransport.AddressOf(Alice), t);
        for (int i = 0; i < 300 && got.Count < 10; i++)
        {
            t += 1 / 60.0;
            a.RunCallbacks(); b.RunCallbacks();
            client.Update(t); server.Update(t);
            if (client.IsConnected && i % 5 == 0 && got.Count + client.Connection!.PendingReliable < 10)
                client.Send(Encoding.UTF8.GetBytes("m" + i), NetDelivery.ReliableOrdered);
        }
        Assert.True(client.IsConnected);
        Assert.Equal(10, got.Count);
        Assert.True(net.MessagesRouted > 20);
    }

    private struct In { public byte B; }

    private sealed class Sum : IRollbackGame<In>
    {
        public int Frame, Value;
        public readonly Dictionary<int, int> History = [];
        public void SaveState(StateBuffer s) { s.Write(Frame); s.Write(Value); }
        public void LoadState(StateBuffer s) { Frame = s.Read<int>(); Value = s.Read<int>(); }
        public void AdvanceFrame(ReadOnlySpan<In> inputs) { Value = Value * 17 + inputs[0].B * 3 + inputs[1].B; History[Frame++] = Value; }
        public ulong Checksum() => (ulong)Value;
    }

    [Fact]
    public void Rollback_Session_Runs_Over_Steam_Relay()
    {
        var net = new FakeSteamNetwork { LossRate = 0.05f };
        using var pa = new FakeSteamPlatform(steamId: Alice, network: net);
        using var pb = new FakeSteamPlatform(steamId: Bob, network: net);
        var ta = new SteamRelayTransport(pa.P2P);
        var tb = new SteamRelayTransport(pb.P2P);
        ta.Allow(Bob); tb.Allow(Alice);
        var ga = new Sum(); var gb = new Sum();
        var sa = new RollbackSession<In>(ga, ta, new RollbackOptions { LocalPlayer = 0, PeerTimeoutTicks = 0 });
        var sb = new RollbackSession<In>(gb, tb, new RollbackOptions { LocalPlayer = 1, PeerTimeoutTicks = 0 });
        sa.AddRemotePlayer(1, SteamRelayTransport.AddressOf(Bob));
        sb.AddRemotePlayer(0, SteamRelayTransport.AddressOf(Alice));
        for (int f = 0; f < 200; f++)
        {
            pa.RunCallbacks(); pb.RunCallbacks();
            sa.Tick(new In { B = (byte)(f % 3) });
            sb.Tick(new In { B = (byte)(f % 5) });
        }
        int confirmed = Math.Min(sa.ConfirmedFrame, sb.ConfirmedFrame);
        Assert.True(confirmed > 150);
        for (int f = 0; f < confirmed; f++) Assert.Equal(ga.History[f], gb.History[f]);
    }
}

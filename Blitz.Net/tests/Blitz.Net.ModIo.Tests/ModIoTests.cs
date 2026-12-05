using System.Net;
using System.Text;
using Blitz.Net.ModIo;

namespace Blitz.Net.ModIo.Tests;

/// <summary>Replays recorded-style JSON fixtures and records every request for assertions.</summary>
internal sealed class FakeModIoHandler : HttpMessageHandler
{
    public sealed record Recorded(HttpMethod Method, Uri Uri, string? Authorization, string? Body, string? ContentType);

    private readonly List<(HttpMethod Method, string PathPrefix, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _routes = [];
    public List<Recorded> Requests { get; } = [];

    public FakeModIoHandler On(HttpMethod method, string pathPrefix, HttpStatusCode status, string? fixture = null, byte[]? bytes = null)
    {
        _routes.Add((method, pathPrefix, _ =>
        {
            var r = new HttpResponseMessage(status);
            if (fixture is not null) r.Content = new StringContent(Fixture(fixture), Encoding.UTF8, "application/json");
            else if (bytes is not null) r.Content = new ByteArrayContent(bytes);
            if (status == HttpStatusCode.TooManyRequests) r.Headers.Add("Retry-After", "60");
            return r;
        }));
        return this;
    }

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new Recorded(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), body, request.Content?.Headers.ContentType?.MediaType));
        foreach (var (method, prefix, respond) in _routes)
            if (method == request.Method && request.RequestUri!.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                return respond(request);
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":{\"code\":404,\"error_ref\":15022,\"message\":\"not found\"}}") };
    }
}

public class ModIoTests
{
    private const long Game = 2;

    private static (ModIoClient Client, FakeModIoHandler Handler) Create(string? token = null)
    {
        var h = new FakeModIoHandler();
        var c = new ModIoClient(new ModIoOptions { GameId = Game, ApiKey = "test-api-key", AccessToken = token }, new HttpClient(h));
        return (c, h);
    }

    [Fact]
    public void Default_Host_Is_The_Per_Game_Host()
    {
        using var c = new ModIoClient(new ModIoOptions { GameId = 1234, ApiKey = "k" });
        Assert.Equal("https://g-1234.modapi.io/v1/", c.Base.AbsoluteUri);
        using var legacy = new ModIoClient(new ModIoOptions { GameId = 1, BaseUri = new Uri("https://api.mod.io/v1") });
        Assert.Equal("https://api.mod.io/v1/", legacy.Base.AbsoluteUri);
    }

    [Fact]
    public async Task Browse_And_Search_Builds_Filters_And_Parses_The_Page()
    {
        var (client, h) = Create();
        h.On(HttpMethod.Get, "/v1/games/2/mods", HttpStatusCode.OK, "mods_page.json");
        var page = await client.GetModsAsync(new ModQuery
        {
            Search = "castle siege", Tags = ["Maps", "PvP"], Sort = ModSort.MostPopular, Limit = 2, Offset = 4,
            NameLike = "Castle*", Filters = new Dictionary<string, string> { ["date_live-min"] = "1700000000" },
        });
        Assert.Equal(2, page.ResultCount);
        Assert.Equal(57, page.ResultTotal);
        var mod = page.Data[0];
        Assert.Equal("Rogue Knight HD Pack", mod.Name);
        Assert.Equal("XanT", mod.SubmittedBy!.Username);
        Assert.Equal("https://example.invalid/images/card_640.png", mod.Logo!.Thumb640x360);
        Assert.Equal(27492, mod.Stats!.DownloadsTotal);
        Assert.Equal("Very Positive", mod.Stats.RatingsDisplayText);
        Assert.Equal("5eb63bbbe01eeed093cb22bb8f5acdc3", mod.Modfile!.Filehash!.Md5);
        Assert.Equal("Maps", page.Data[1].Tags[0].Name);

        var q = h.Requests[0].Uri.Query;
        Assert.Contains("_q=castle%20siege", q);
        Assert.Contains("tags-in=Maps%2CPvP", q);
        Assert.Contains("_sort=-popular", q);
        Assert.Contains("_limit=2", q);
        Assert.Contains("_offset=4", q);
        Assert.Contains("name-lk=Castle%2A", q);
        Assert.Contains("date_live-min=1700000000", q);
        Assert.Contains("api_key=test-api-key", q);
        Assert.Null(h.Requests[0].Authorization);
    }

    [Fact]
    public async Task Get_Mod_And_Files()
    {
        var (client, h) = Create();
        h.On(HttpMethod.Get, "/v1/games/2/mods/2/files", HttpStatusCode.OK, "files_page.json")
         .On(HttpMethod.Get, "/v1/games/2/mods/2", HttpStatusCode.OK, "mod.json");
        var mod = await client.GetModAsync(2);
        Assert.Equal("rogue-knight-hd-pack", mod.NameId);
        var files = await client.GetModFilesAsync(2);
        var f = Assert.Single(files.Data);
        Assert.Equal("1.3", f.Version);
        Assert.StartsWith("https://g-2.modapi.io/v1/games/2/mods/2/files/2/download/", f.Download!.BinaryUrl);
        Assert.Contains("_sort=-date_added", h.Requests[1].Uri.Query);
    }

    [Fact]
    public async Task Email_Login_Stores_The_Token_And_Uses_It()
    {
        var (client, h) = Create();
        h.On(HttpMethod.Post, "/v1/oauth/emailrequest", HttpStatusCode.OK, "email_request.json")
         .On(HttpMethod.Post, "/v1/oauth/emailexchange", HttpStatusCode.OK, "email_exchange.json")
         .On(HttpMethod.Get, "/v1/me", HttpStatusCode.OK, "me.json");
        var sent = await client.RequestEmailCodeAsync("player@example.com");
        Assert.Equal(200, sent.Code);
        Assert.Equal("api_key=test-api-key&email=player%40example.com", h.Requests[0].Body);
        Assert.Equal("application/x-www-form-urlencoded", h.Requests[0].ContentType);

        var token = await client.ExchangeEmailCodeAsync("12345");
        Assert.StartsWith("eyJ0", token.AccessToken);
        Assert.Equal(token.AccessToken, client.Options.AccessToken);
        Assert.Contains("security_code=12345", h.Requests[1].Body);

        var me = await client.GetMeAsync();
        Assert.Equal("XanT", me.Username);
        Assert.Equal("Bearer " + token.AccessToken, h.Requests[2].Authorization);
        Assert.DoesNotContain("api_key", h.Requests[2].Uri.Query); // the token replaces the key once logged in
    }

    [Fact]
    public async Task Subscribe_Unsubscribe_Rate()
    {
        var (client, h) = Create(token: "tok");
        h.On(HttpMethod.Post, "/v1/games/2/mods/2/subscribe", HttpStatusCode.Created, "mod.json")
         .On(HttpMethod.Delete, "/v1/games/2/mods/2/subscribe", HttpStatusCode.NoContent)
         .On(HttpMethod.Post, "/v1/games/2/mods/2/ratings", HttpStatusCode.Created, "rating.json");
        var mod = await client.SubscribeAsync(2);
        Assert.Equal(2, mod.Id);
        await client.UnsubscribeAsync(2);
        var r = await client.RateAsync(2, -1);
        Assert.Equal(201, r.Code);
        Assert.Equal("rating=-1", h.Requests[2].Body);
        Assert.All(h.Requests, x => Assert.Equal("Bearer tok", x.Authorization));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.RateAsync(2, 5));
    }

    [Fact]
    public async Task User_Actions_Without_Token_Fail_Fast()
    {
        var (client, h) = Create();
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SubscribeAsync(2));
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Api_Errors_Are_Parsed()
    {
        var (client, h) = Create(token: "expired");
        h.On(HttpMethod.Post, "/v1/games/2/mods/2/subscribe", HttpStatusCode.Unauthorized, "error_401.json")
         .On(HttpMethod.Post, "/v1/games/2/mods/3/files", HttpStatusCode.UnprocessableEntity, "error_422.json")
         .On(HttpMethod.Get, "/v1/games/2/mods", HttpStatusCode.TooManyRequests, "error_429.json");
        var e401 = await Assert.ThrowsAsync<ModIoException>(() => client.SubscribeAsync(2));
        Assert.Equal(HttpStatusCode.Unauthorized, e401.Status);
        Assert.Equal(11005, e401.ErrorRef);

        var zip = Path.GetTempFileName();
        await File.WriteAllTextAsync(zip, "zip");
        try
        {
            var e422 = await Assert.ThrowsAsync<ModIoException>(() => client.UploadModFileAsync(3, new ModFileUpload { FilePath = zip, Version = new string('v', 60) }));
            Assert.Equal(13009, e422.ErrorRef);
            Assert.Contains("version", e422.FieldErrors.Keys);
        }
        finally { File.Delete(zip); }

        var e429 = await Assert.ThrowsAsync<ModIoException>(() => client.GetModsAsync());
        Assert.Equal(TimeSpan.FromSeconds(60), e429.RetryAfter);
    }

    [Fact]
    public async Task Upload_Sends_Multipart_With_Md5()
    {
        var (client, h) = Create(token: "tok");
        h.On(HttpMethod.Post, "/v1/games/2/mods/2/files", HttpStatusCode.Created, "modfile.json");
        var zip = Path.GetTempFileName();
        await File.WriteAllTextAsync(zip, "hello world");
        try
        {
            var progress = new List<ModDownloadProgress>();
            var file = await client.UploadModFileAsync(2, new ModFileUpload { FilePath = zip, Version = "2.0", Changelog = "new castle" }, new Sync(progress.Add));
            Assert.Equal(9, file.Id);
            var req = h.Requests[0];
            Assert.Equal("multipart/form-data", req.ContentType);
            Assert.Contains("name=filedata", req.Body);
            Assert.Contains("hello world", req.Body);
            Assert.Contains("5eb63bbbe01eeed093cb22bb8f5acdc3", req.Body); // filehash
            Assert.Contains("name=version", req.Body);
            Assert.Contains("new castle", req.Body);
            Assert.Equal(11, progress[^1].BytesReceived);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public async Task Download_Verifies_Md5_And_Reports_Progress()
    {
        var (client, h) = Create();
        h.On(HttpMethod.Get, "/v1/games/2/mods/2/files/2/download", HttpStatusCode.OK, bytes: "hello world"u8.ToArray());
        h.On(HttpMethod.Get, "/v1/games/2/mods/2", HttpStatusCode.OK, "mod.json");
        var mod = await client.GetModAsync(2);
        var dest = Path.Combine(Path.GetTempPath(), "blitz-modio-" + Guid.NewGuid() + ".zip");
        try
        {
            var progress = new List<ModDownloadProgress>();
            await client.DownloadModFileAsync(mod.Modfile!, dest, new Sync(progress.Add));
            Assert.Equal("hello world", await File.ReadAllTextAsync(dest));
            Assert.Equal(11, progress[^1].BytesReceived);
            Assert.Equal(1.0, progress[^1].Fraction);
            Assert.False(File.Exists(dest + ".part"));
        }
        finally { File.Delete(dest); }
    }

    [Fact]
    public async Task Download_With_Bad_Checksum_Is_Deleted()
    {
        var (client, h) = Create();
        h.On(HttpMethod.Get, "/v1/games/2/mods/2/files/2/download", HttpStatusCode.OK, bytes: "tampered!!!"u8.ToArray());
        h.On(HttpMethod.Get, "/v1/games/2/mods/2", HttpStatusCode.OK, "mod.json");
        var mod = await client.GetModAsync(2);
        var dest = Path.Combine(Path.GetTempPath(), "blitz-modio-" + Guid.NewGuid() + ".zip");
        var ex = await Assert.ThrowsAsync<ModIoChecksumException>(() => client.DownloadModFileAsync(mod.Modfile!, dest));
        Assert.Equal("5eb63bbbe01eeed093cb22bb8f5acdc3", ex.Expected);
        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".part"));
    }

    [Fact]
    public async Task Virus_Flagged_Files_Are_Refused()
    {
        var (client, _) = Create();
        var f = new ModFile { Id = 5, VirusPositive = 1, Download = new ModDownload { BinaryUrl = "https://example.invalid/x" } };
        await Assert.ThrowsAsync<ModIoException>(() => client.DownloadModFileAsync(f, Path.GetTempFileName()));
    }

    [Fact]
    public async Task Subscriptions_Query_The_Game()
    {
        var (client, h) = Create(token: "tok");
        h.On(HttpMethod.Get, "/v1/me/subscribed", HttpStatusCode.OK, "mods_page.json");
        var subs = await client.GetSubscriptionsAsync();
        Assert.Equal(2, subs.Data.Count);
        Assert.Contains("game_id=2", h.Requests[0].Uri.Query);
    }

    private sealed class Sync(Action<ModDownloadProgress> a) : IProgress<ModDownloadProgress>
    {
        public void Report(ModDownloadProgress value) => a(value);
    }
}
